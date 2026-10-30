using System.Reflection;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Scheduling;

/// <summary>
/// scheduling spec, "Storage-level transaction conflict": a booking that loses for any storage reason is "slot taken"
/// with alternatives and leaves no partial records. DynamoDB Local never reports <c>TransactionConflict</c>
/// (design D13), so a test double raises it while every other call reaches the real emulator.
/// </summary>
public sealed class BookingConflictTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    // Sunday 29 November 2026, 12:00 UTC; the business is open Monday to Friday, 08:00–17:00 Chicago time.
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MondayTwoPm = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero); // 14:00 CST

    private static readonly BusinessProfile Profile = new("Main Street Plumbing", "America/Chicago",
        [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
            .Select(d => new BusinessHours(d, new(8, 0), new(17, 0)))],
        "Springfield", ["62701"], "Hi", "", "", ["plumbing"]);

    private static readonly SchedulingSettings Settings = SchedulingSettings.Default;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (AppointmentBookingService Service, DynamoScheduleStore Store) For(string tenantId, IAmazonDynamoDB? client = null)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(client ?? fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var store = new DynamoScheduleStore(table, new TenantKeys(context));
        return (new AppointmentBookingService(store, new FixedTime(Now)), store);
    }

    private static BookingDetails Details(DateTimeOffset start) => new(start, "Pat Caller", "+15555550123", "1 Main St", "conv-1");

    private async Task<List<string>> TenantItemsAsync(string tenantId)
    {
        var scan = await fixture.Client.ScanAsync(new ScanRequest { TableName = fixture.TableName }, Ct);
        return [.. scan.Items
            .Where(i => i["PK"].S == $"T#{tenantId}" || i["PK"].S.StartsWith($"T#{tenantId}#", StringComparison.Ordinal))
            .Select(i => $"{i["PK"].S} / {i["SK"].S}")
            .Order()];
    }

    [Theory]
    [InlineData("TransactionConflict")]
    [InlineData("ConditionalCheckFailed")]
    public async Task Storage_level_conflict_is_slot_taken_with_alternatives_and_no_partial_records(string reason)
    {
        var tenant = $"tenant-conflict-{reason.ToLowerInvariant()}";

        // An existing booking at 10:00 Monday, made normally.
        Assert.IsType<BookingConfirmed>(await For(tenant).Service.BookAsync(Profile, Settings, Details(MondayTwoPm.AddHours(-4)), Ct));
        var before = await TenantItemsAsync(tenant);

        var (service, _) = For(tenant, ConflictingClient.Wrap(fixture.Client, reason));
        var result = await service.BookAsync(Profile, Settings, Details(MondayTwoPm), Ct);

        var taken = Assert.IsType<BookingSlotTaken>(result);
        Assert.Equal(Settings.MaxResults, taken.Alternatives.Count);
        Assert.DoesNotContain(taken.Alternatives, s => s.StartUtc == MondayTwoPm.AddHours(-4)); // the 10:00 booking
        Assert.Equal(before, await TenantItemsAsync(tenant));                                   // nothing new written
    }

    [Fact]
    public async Task Other_transaction_failures_are_not_disguised_as_slot_taken()
    {
        var (service, _) = For("tenant-validation", ConflictingClient.Wrap(fixture.Client, "ValidationError"));

        await Assert.ThrowsAsync<TransactionCanceledException>(() => service.BookAsync(Profile, Settings, Details(MondayTwoPm), Ct));
    }

    // --- the booking service on the real store ---

    [Fact]
    public async Task Successful_booking_confirms_the_local_time()
    {
        var (service, store) = For("tenant-confirm");

        var confirmed = Assert.IsType<BookingConfirmed>(await service.BookAsync(Profile, Settings, Details(MondayTwoPm), Ct));

        Assert.Equal("Monday, November 30 at 2 PM", confirmed.SpokenTime);
        Assert.Equal(MondayTwoPm.AddHours(2), confirmed.Appointment.EndUtc);
        Assert.NotNull(await store.GetAppointmentAsync(confirmed.Appointment.Id, Ct));
    }

    [Fact]
    public async Task Second_booking_for_a_taken_slot_gets_alternatives()
    {
        var (service, _) = For("tenant-second");
        await service.BookAsync(Profile, Settings, Details(MondayTwoPm), Ct);

        var taken = Assert.IsType<BookingSlotTaken>(await service.BookAsync(Profile, Settings, Details(MondayTwoPm), Ct));

        Assert.NotEmpty(taken.Alternatives);
        Assert.DoesNotContain(taken.Alternatives, s => s.StartUtc == MondayTwoPm);
    }

    [Fact]
    public async Task Booking_outside_offered_availability_is_unavailable_with_alternatives()
    {
        // spec: "Booking outside offered availability" — 03:00 on a day the business opens at 08:00.
        var tenant = "tenant-3am";
        var threeAm = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero); // 03:00 CST

        var result = await For(tenant).Service.BookAsync(Profile, Settings, Details(threeAm), Ct);

        var unavailable = Assert.IsType<BookingTimeUnavailable>(result);
        Assert.Equal(["Monday, November 30 at 8 AM", "Monday, November 30 at 10 AM", "Monday, November 30 at 12 PM"],
            unavailable.Alternatives.Select(s => s.Spoken));
        Assert.Empty(await TenantItemsAsync(tenant));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Forwards every call to the real client, except that booking transactions are cancelled with <c>reason</c>.</summary>
    public class ConflictingClient : DispatchProxy
    {
        private IAmazonDynamoDB _inner = null!;
        private string _reason = null!;

        public static IAmazonDynamoDB Wrap(IAmazonDynamoDB inner, string reason)
        {
            var client = Create<IAmazonDynamoDB, ConflictingClient>();
            var proxy = (ConflictingClient)(object)client;
            proxy._inner = inner;
            proxy._reason = reason;
            return client;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IAmazonDynamoDB.TransactWriteItemsAsync))
            {
                // As DynamoDB reports it: one reason per item, "None" for the items that did not cause the cancellation.
                var items = ((TransactWriteItemsRequest)args![0]!).TransactItems;
                throw new TransactionCanceledException($"Transaction cancelled ({_reason}).")
                {
                    CancellationReasons = [.. items.Select((_, i) => new CancellationReason { Code = i == 1 ? _reason : "None" })],
                };
            }

            try
            {
                return targetMethod.Invoke(_inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }
    }
}
