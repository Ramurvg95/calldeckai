using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Notifications;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Notifications;

/// <summary>
/// <c>T#{tenant}</c> / <c>NOTIFY#{conversationId}#{kind}</c> (design N2). Claims are conditional writes: the first
/// creates the record, later ones may take over only a failed record or an expired lease; every status change is
/// conditional on still holding the lease.
/// </summary>
public sealed class DynamoNotificationStore(TenantScopedTable table, TenantKeys keys) : INotificationStore
{
    public const string SortKeyPrefix = "NOTIFY#";

    public async Task<NotificationClaim?> ClaimAsync(string conversationId, NotificationKind kind, DateTimeOffset nowUtc, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        var claim = new NotificationClaim(conversationId, kind, Guid.NewGuid().ToString("N"), nowUtc + lease);
        var item = Key(conversationId, kind);
        item["ConversationId"] = new() { S = conversationId };
        item["Kind"] = new() { S = KindName(kind) };
        item["Status"] = new() { S = StatusName(NotificationStatus.Sending) };
        item["Attempts"] = new() { N = "1" };
        item["LeaseId"] = new() { S = claim.LeaseId };
        item["LeaseUntil"] = new() { N = Millis(claim.LeaseUntilUtc) };
        try
        {
            await table.PutItemAsync(new PutItemRequest { Item = item, ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
            return claim;
        }
        catch (ConditionalCheckFailedException)
        {
            // Exists: fall through to a take-over.
        }

        try
        {
            await table.UpdateItemAsync(new UpdateItemRequest
            {
                Key = Key(conversationId, kind),
                UpdateExpression = "SET #status = :sending, LeaseId = :lease, LeaseUntil = :until, Attempts = Attempts + :one",
                ConditionExpression = "#status = :failed OR (#status = :sending AND LeaseUntil < :now) OR (#status = :skipped AND Reason = :noConsent)",
                ExpressionAttributeNames = new() { ["#status"] = "Status" },
                ExpressionAttributeValues = new()
                {
                    [":sending"] = new() { S = StatusName(NotificationStatus.Sending) },
                    [":failed"] = new() { S = StatusName(NotificationStatus.Failed) },
                    [":skipped"] = new() { S = StatusName(NotificationStatus.Skipped) },
                    [":noConsent"] = new() { S = NotificationService.NoConsent },
                    [":lease"] = new() { S = claim.LeaseId },
                    [":until"] = new() { N = Millis(claim.LeaseUntilUtc) },
                    [":now"] = new() { N = Millis(nowUtc) },
                    [":one"] = new() { N = "1" },
                },
            }, cancellationToken);
            return claim;
        }
        catch (ConditionalCheckFailedException)
        {
            return null; // sent, skipped, or another attempt holds a live lease
        }
    }

    public Task<bool> MarkSentAsync(NotificationClaim claim, DateTimeOffset sentAtUtc, int recipients, CancellationToken cancellationToken = default) =>
        FinishAsync(claim, NotificationStatus.Sent, "SentAtUtc = :sentAt, Recipients = :recipients", ", Reason", new()
        {
            [":sentAt"] = new() { S = sentAtUtc.ToString("O", CultureInfo.InvariantCulture) },
            [":recipients"] = new() { N = recipients.ToString(CultureInfo.InvariantCulture) },
        }, cancellationToken);

    public Task<bool> MarkFailedAsync(NotificationClaim claim, string reason, CancellationToken cancellationToken = default) =>
        FinishAsync(claim, NotificationStatus.Failed, "Reason = :reason", "", new() { [":reason"] = new() { S = reason } }, cancellationToken);

    public Task<bool> MarkSkippedAsync(NotificationClaim claim, string reason, CancellationToken cancellationToken = default) =>
        FinishAsync(claim, NotificationStatus.Skipped, "Reason = :reason", "", new() { [":reason"] = new() { S = reason } }, cancellationToken);

    public async Task<IReadOnlyList<NotificationRecord>> ListAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var response = await table.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :prefix)",
            ExpressionAttributeValues = new()
            {
                [":pk"] = new() { S = keys.Tenant },
                [":prefix"] = new() { S = SortKeyPrefix + Segment(conversationId) + "#" },
            },
            ConsistentRead = true,
        }, cancellationToken);
        return
        [
            .. response.Items.Select(item => new NotificationRecord(
                item["ConversationId"].S,
                ParseKind(item["Kind"].S),
                ParseStatus(item["Status"].S),
                int.Parse(item["Attempts"].N, CultureInfo.InvariantCulture),
                item.TryGetValue("Recipients", out var recipients) ? int.Parse(recipients.N, CultureInfo.InvariantCulture) : 0,
                item.TryGetValue("SentAtUtc", out var sentAt) ? DateTimeOffset.Parse(sentAt.S, CultureInfo.InvariantCulture) : null,
                item.TryGetValue("Reason", out var reason) ? reason.S : null))
            .OrderBy(r => r.Kind),
        ];
    }

    private async Task<bool> FinishAsync(
        NotificationClaim claim, NotificationStatus status, string set, string alsoRemove, Dictionary<string, AttributeValue> values, CancellationToken cancellationToken)
    {
        values[":status"] = new() { S = StatusName(status) };
        values[":sending"] = new() { S = StatusName(NotificationStatus.Sending) };
        values[":lease"] = new() { S = claim.LeaseId };
        try
        {
            await table.UpdateItemAsync(new UpdateItemRequest
            {
                Key = Key(claim.ConversationId, claim.Kind),
                UpdateExpression = $"SET #status = :status, {set} REMOVE LeaseId, LeaseUntil{alsoRemove}",
                ConditionExpression = "#status = :sending AND LeaseId = :lease",
                ExpressionAttributeNames = new() { ["#status"] = "Status" },
                ExpressionAttributeValues = values,
            }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    private Dictionary<string, AttributeValue> Key(string conversationId, NotificationKind kind) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = $"{SortKeyPrefix}{Segment(conversationId)}#{KindName(kind)}" },
    };

    private static string Segment(string conversationId) =>
        string.IsNullOrEmpty(conversationId) || conversationId.Contains('#')
            ? throw new ArgumentException("A conversation id must be non-empty and must not contain '#'.", nameof(conversationId))
            : conversationId;

    private static string Millis(DateTimeOffset at) => at.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    public static string KindName(NotificationKind kind) => kind switch
    {
        NotificationKind.Safety => "safety",
        NotificationKind.UrgentBooking => "urgent_booking",
        NotificationKind.UrgentCallback => "urgent_callback",
        NotificationKind.TransferRequested => "transfer_requested",
        NotificationKind.BookingConfirmation => "booking_confirmation",
        NotificationKind.CallbackConfirmation => "callback_confirmation",
        NotificationKind.OrderPlaced => "order_placed",
        NotificationKind.OrderConfirmation => "order_confirmation",
        NotificationKind.OrderReady => "order_ready",
        NotificationKind.OrderPickupChanged => "order_pickup_changed",
        NotificationKind.OrderPickupChangedText => "order_pickup_changed_text",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static NotificationKind ParseKind(string name) => name switch
    {
        "safety" => NotificationKind.Safety,
        "urgent_booking" => NotificationKind.UrgentBooking,
        "urgent_callback" => NotificationKind.UrgentCallback,
        "transfer_requested" => NotificationKind.TransferRequested,
        "booking_confirmation" => NotificationKind.BookingConfirmation,
        "callback_confirmation" => NotificationKind.CallbackConfirmation,
        "order_placed" => NotificationKind.OrderPlaced,
        "order_confirmation" => NotificationKind.OrderConfirmation,
        "order_ready" => NotificationKind.OrderReady,
        "order_pickup_changed" => NotificationKind.OrderPickupChanged,
        "order_pickup_changed_text" => NotificationKind.OrderPickupChangedText,
        _ => throw new InvalidOperationException($"Unknown notification kind '{name}'."),
    };

    private static string StatusName(NotificationStatus status) => status.ToString().ToLowerInvariant();

    private static NotificationStatus ParseStatus(string name) => Enum.Parse<NotificationStatus>(name, ignoreCase: true);
}
