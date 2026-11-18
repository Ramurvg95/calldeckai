using System.Globalization;
using System.Text.Json;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Callbacks;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Ordering;

/// <summary>
/// <c>T#{tenant}</c> / <c>CALLBACK#{id}</c> (kitchen-callbacks): the task as JSON with a version, indexed on GSI1 as
/// <c>T#{tenant}#CALLBACKS</c> / <c>{createdAtUtc ISO}#{id}</c> for a day's list, removed by TTL 30 days later.
/// </summary>
public sealed class DynamoCallbackStore(TenantScopedTable table, TenantKeys keys) : ICallbackStore
{
    private const string Prefix = "CALLBACK#";
    private const string VersionAttribute = "Version";
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<bool> CreateAsync(CallbackTask task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        try
        {
            await table.PutItemAsync(new PutItemRequest { Item = Item(task), ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false; // created by an earlier report or tool call
        }
    }

    public async Task<CallbackTask?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(id), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet ? JsonSerializer.Deserialize<CallbackTask>(response.Item["Data"].S, Json) : null;
    }

    public async Task<IReadOnlyList<CallbackTask>> ListAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var tasks = new List<CallbackTask>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var page = await table.QueryAsync(new QueryRequest
            {
                IndexName = DispatchTable.Gsi1Name,
                KeyConditionExpression = "GSI1PK = :pk AND GSI1SK BETWEEN :from AND :to",
                ExpressionAttributeValues = new()
                {
                    [":pk"] = new() { S = keys.Partition("CALLBACKS") },
                    [":from"] = new() { S = Time(fromUtc) },
                    [":to"] = new() { S = Time(toUtc) },
                },
                ExclusiveStartKey = startKey,
            }, cancellationToken);
            tasks.AddRange((page.Items ?? []).Select(i => JsonSerializer.Deserialize<CallbackTask>(i["Data"].S, Json)!));
            startKey = page.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return tasks;
    }

    public async Task<CallbackTask?> UpdateAsync(CallbackTask task, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        var saved = task with { Version = expectedVersion + 1 };
        try
        {
            await table.PutItemAsync(new PutItemRequest
            {
                Item = Item(saved),
                ConditionExpression = "attribute_exists(PK) AND #version = :expected",
                ExpressionAttributeNames = new() { ["#version"] = VersionAttribute },
                ExpressionAttributeValues = new() { [":expected"] = new() { N = expectedVersion.ToString(CultureInfo.InvariantCulture) } },
            }, cancellationToken);
            return saved;
        }
        catch (ConditionalCheckFailedException)
        {
            return null; // done on another screen
        }
    }

    private Dictionary<string, AttributeValue> Item(CallbackTask task)
    {
        var item = Key(task.Id);
        item["Data"] = new() { S = JsonSerializer.Serialize(task, Json) };
        item[VersionAttribute] = new() { N = task.Version.ToString(CultureInfo.InvariantCulture) };
        item[DispatchTable.Gsi1PartitionKey] = new() { S = keys.Partition("CALLBACKS") };
        item[DispatchTable.Gsi1SortKey] = new() { S = $"{Time(task.CreatedAtUtc)}#{task.Id}" };
        item[DispatchTable.TimeToLiveAttribute] = new() { N = (task.CreatedAtUtc + KeptFor).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) };
        return item;
    }

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private Dictionary<string, AttributeValue> Key(string id) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = Prefix + id },
    };
}
