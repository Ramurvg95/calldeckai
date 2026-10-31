using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Telephony;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Telephony;

/// <summary>
/// <c>T#{tenant}</c> / <c>TOOL#{key}</c> (AP13): a claim written with <c>attribute_not_exists</c>, then the outcome.
/// Items carry <c>ExpiresAt</c>, so DynamoDB deletes them 30 days later (design D7).
/// </summary>
public sealed class DynamoToolResultStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : IToolResultStore
{
    public const string SortKeyPrefix = "TOOL#";

    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private const string StatusAttribute = "Status";
    private const string IsErrorAttribute = "IsError";
    private const string TextAttribute = "Text";
    private const string Running = "running";
    private const string Finished = "finished";

    public async Task<ToolCallRecord?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(key), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet)
        {
            return null;
        }

        var item = response.Item;
        return item[StatusAttribute].S == Finished
            ? new ToolCallFinished(new StoredToolOutcome(item[IsErrorAttribute].BOOL == true, item[TextAttribute].S))
            : new ToolCallRunning();
    }

    public async Task<bool> TryClaimAsync(string key, string tool, CancellationToken cancellationToken = default)
    {
        var item = Key(key);
        item[StatusAttribute] = new() { S = Running };
        item["Tool"] = new() { S = tool };
        item[DispatchTable.TimeToLiveAttribute] = Expiry();
        try
        {
            await table.PutItemAsync(new PutItemRequest { Item = item, ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    public Task CompleteAsync(string key, StoredToolOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(key),
            UpdateExpression = "SET #status = :finished, #isError = :isError, #text = :text, #expires = :expires",
            ConditionExpression = "attribute_exists(PK)",
            ExpressionAttributeNames = new()
            {
                ["#status"] = StatusAttribute,
                ["#isError"] = IsErrorAttribute,
                ["#text"] = TextAttribute,
                ["#expires"] = DispatchTable.TimeToLiveAttribute,
            },
            ExpressionAttributeValues = new()
            {
                [":finished"] = new() { S = Finished },
                [":isError"] = new() { BOOL = outcome.IsError },
                [":text"] = new() { S = outcome.Text },
                [":expires"] = Expiry(),
            },
        }, cancellationToken);
    }

    public Task ReleaseAsync(string key, CancellationToken cancellationToken = default) =>
        table.DeleteItemAsync(new DeleteItemRequest
        {
            Key = Key(key),
            ConditionExpression = "#status = :running",
            ExpressionAttributeNames = new() { ["#status"] = StatusAttribute },
            ExpressionAttributeValues = new() { [":running"] = new() { S = Running } },
        }, cancellationToken);

    private AttributeValue Expiry() =>
        new() { N = (time.GetUtcNow() + Retention).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) };

    private Dictionary<string, AttributeValue> Key(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 256)
        {
            throw new ArgumentException("A tool-call key must be non-empty and at most 256 characters.", nameof(key));
        }

        return new Dictionary<string, AttributeValue>
        {
            [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
            [DispatchTable.SortKey] = new() { S = SortKeyPrefix + key },
        };
    }
}
