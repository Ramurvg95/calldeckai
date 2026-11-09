using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Scheduling;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Scheduling;

/// <summary>
/// Appointments and slot claims (design D7):
/// <list type="bullet">
/// <item><c>T#{tenant}</c> / <c>APPT#{id}</c>: the appointment, stored whole as JSON.</item>
/// <item><c>T#{tenant}#RES#{resource}</c> / <c>UNIT#{yyyy-MM-ddTHH:mmZ}</c>: one claim per booked unit; the fixed-width
/// UTC key sorts by time, so a day's busy units are one range Query (AP6).</item>
/// </list>
/// A booking puts the appointment and every claim in one transaction, each claim guarded by
/// <c>attribute_not_exists(PK)</c> (AP7).
/// </summary>
public sealed class DynamoScheduleStore(TenantScopedTable table, TenantKeys keys) : IScheduleStore
{
    public const string AppointmentPrefix = "APPT#";
    public const string UnitPrefix = "UNIT#";

    // TransactWriteItems allows 100 items: the appointment, the claims, and room for later additions (AP7).
    public const int MaxUnitsPerBooking = 90;

    private const string DataAttribute = "Data";
    private const string AppointmentIdAttribute = "AppointmentId";
    private const string UnitFormat = "yyyy-MM-dd'T'HH:mm'Z'";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public async Task<IReadOnlySet<DateTimeOffset>> GetBusyUnitsAsync(
        string resourceId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var units = new HashSet<DateTimeOffset>();
        if (toUtc <= fromUtc)
        {
            return units;
        }

        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var page = await table.QueryAsync(new QueryRequest
            {
                // BETWEEN is inclusive, so the upper bound is the last minute before toUtc.
                KeyConditionExpression = "PK = :pk AND SK BETWEEN :from AND :to",
                ExpressionAttributeValues = new()
                {
                    [":pk"] = new() { S = keys.Resource(resourceId) },
                    [":from"] = new() { S = UnitKey(fromUtc) },
                    [":to"] = new() { S = UnitKey(toUtc.AddMinutes(-1)) },
                },
                ProjectionExpression = "SK",
                ConsistentRead = true,
                ExclusiveStartKey = startKey,
            }, cancellationToken);

            foreach (var item in page.Items ?? [])
            {
                units.Add(ParseUnitKey(item[DispatchTable.SortKey].S));
            }

            startKey = page.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return units;
    }

    public async Task<BookingOutcome> TryBookAsync(BookingRequest request, CancellationToken cancellationToken = default)
    {
        var appointment = request.Appointment;
        Validate(request);

        var items = new List<TransactWriteItem>
        {
            new()
            {
                Put = new Put
                {
                    Item = new Dictionary<string, AttributeValue>
                    {
                        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                        [DispatchTable.SortKey] = new() { S = AppointmentPrefix + appointment.Id },
                        [DataAttribute] = new() { S = JsonSerializer.Serialize(appointment, Json) },
                    },
                    ConditionExpression = "attribute_not_exists(PK)",
                },
            },
        };

        var resource = keys.Resource(appointment.ResourceId);
        items.AddRange(request.Units.Select(unit => new TransactWriteItem
        {
            Put = new Put
            {
                Item = new Dictionary<string, AttributeValue>
                {
                    [DispatchTable.PartitionKey] = new() { S = resource },
                    [DispatchTable.SortKey] = new() { S = UnitKey(unit) },
                    [AppointmentIdAttribute] = new() { S = appointment.Id },
                },
                ConditionExpression = "attribute_not_exists(PK)",
            },
        }));

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = items }, cancellationToken);
            return new Booked(appointment);
        }
        catch (TransactionCanceledException ex) when (IsLostRace(ex))
        {
            // All or nothing: no appointment and no claim from this request was written.
            return new SlotTaken();
        }
    }

    public async Task<Appointment?> GetAppointmentAsync(string appointmentId, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                [DispatchTable.SortKey] = new() { S = AppointmentPrefix + appointmentId },
            },
            ConsistentRead = true,
        }, cancellationToken);

        return response.IsItemSet ? JsonSerializer.Deserialize<Appointment>(response.Item[DataAttribute].S, Json) : null;
    }

    public async Task ReleaseAsync(BookingRequest booking, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(booking);
        Validate(booking);
        var appointment = booking.Appointment;
        var id = new Dictionary<string, AttributeValue> { [":id"] = new() { S = appointment.Id } };

        var items = new List<TransactWriteItem>
        {
            new()
            {
                Delete = new Delete
                {
                    Key = new Dictionary<string, AttributeValue>
                    {
                        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                        [DispatchTable.SortKey] = new() { S = AppointmentPrefix + appointment.Id },
                    },
                    ConditionExpression = "attribute_exists(PK)",
                },
            },
        };

        var resource = keys.Resource(appointment.ResourceId);
        items.AddRange(booking.Units.Select(unit => new TransactWriteItem
        {
            Delete = new Delete
            {
                Key = new Dictionary<string, AttributeValue>
                {
                    [DispatchTable.PartitionKey] = new() { S = resource },
                    [DispatchTable.SortKey] = new() { S = UnitKey(unit) },
                },
                // Only this appointment's own claims: never another booking's.
                ConditionExpression = "#appointment = :id",
                ExpressionAttributeNames = new() { ["#appointment"] = AppointmentIdAttribute },
                ExpressionAttributeValues = id,
            },
        }));

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = items }, cancellationToken);
        }
        catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(r => r.Code == "ConditionalCheckFailed") == true)
        {
            // Already released (or never booked): nothing to undo, and all or nothing means nothing was deleted.
        }
    }

    /// <summary>
    /// A booking that loses to another one is cancelled with <c>ConditionalCheckFailed</c> (a unit is already claimed)
    /// or <c>TransactionConflict</c> (a concurrent transaction touched the same unit). Both mean the slot is taken.
    /// </summary>
    internal static bool IsLostRace(TransactionCanceledException ex) =>
        ex.CancellationReasons?.Any(r => r.Code is "ConditionalCheckFailed" or "TransactionConflict") == true;

    internal static string UnitKey(DateTimeOffset unit) =>
        UnitPrefix + unit.UtcDateTime.ToString(UnitFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUnitKey(string sortKey) =>
        new(DateTime.ParseExact(sortKey[UnitPrefix.Length..], UnitFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal), TimeSpan.Zero);

    private static void Validate(BookingRequest request)
    {
        var appointment = request.Appointment;
        if (string.IsNullOrWhiteSpace(appointment.Id) || appointment.Id.Contains('#'))
        {
            throw new ArgumentException("The appointment id must be non-empty and must not contain '#'.", nameof(request));
        }

        if (appointment.EndUtc <= appointment.StartUtc)
        {
            throw new ArgumentException("The appointment must end after it starts.", nameof(request));
        }

        if (request.Units.Count == 0 || request.Units.Count > MaxUnitsPerBooking
            || request.Units.Distinct().Count() != request.Units.Count
            || request.Units.Any(u => u < appointment.StartUtc || u >= appointment.EndUtc || u.UtcDateTime.Second != 0))
        {
            throw new ArgumentException(
                $"A booking claims 1–{MaxUnitsPerBooking} distinct whole-minute units within the appointment.", nameof(request));
        }
    }
}
