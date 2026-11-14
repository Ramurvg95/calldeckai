using System.Globalization;
using System.Text.Json;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Ordering;
using DispatchAi.Domain.Orders;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Ordering;

/// <summary>
/// Placed orders (phone-ordering design P5):
/// <list type="bullet">
/// <item><c>T#{t}</c> / <c>ORDER#{orderId}</c>: the order as JSON, indexed on GSI1 <c>T#{t}#ORDERS</c> by time for the
/// kitchen screen later.</item>
/// <item><c>T#{t}</c> / <c>ORDERSEQ#{yyyy-MM-dd}</c>: the day's counter, incremented atomically.</item>
/// </list>
/// </summary>
public sealed class DynamoOrderStore(TenantScopedTable table, TenantKeys keys) : IOrderStore
{
    private const string OrderPrefix = "ORDER#";
    private const string SequencePrefix = "ORDERSEQ#";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<long> NextSequenceAsync(DateOnly localDate, CancellationToken cancellationToken = default)
    {
        var response = await table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(SequencePrefix + localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            UpdateExpression = "ADD #next :one",
            ExpressionAttributeNames = new() { ["#next"] = "Next" },
            ExpressionAttributeValues = new() { [":one"] = new() { N = "1" } },
            ReturnValues = "UPDATED_NEW",
        }, cancellationToken);
        return long.Parse(response.Attributes["Next"].N, CultureInfo.InvariantCulture);
    }

    public async Task<bool> SaveAsync(PlacedOrder order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        var item = Key(OrderPrefix + order.OrderId);
        item["Data"] = new() { S = JsonSerializer.Serialize(order, Json) };
        item[DispatchTable.Gsi1PartitionKey] = new() { S = keys.Partition("ORDERS") };
        item[DispatchTable.Gsi1SortKey] = new() { S = SortKey(order) };
        try
        {
            await table.PutItemAsync(new PutItemRequest { Item = item, ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false; // another attempt saved this order first
        }
    }

    public async Task<PlacedOrder?> GetAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(OrderPrefix + orderId), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet ? JsonSerializer.Deserialize<PlacedOrder>(response.Item["Data"].S, Json) : null;
    }

    public async Task<IReadOnlyList<PlacedOrder>> ListAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var orders = new List<PlacedOrder>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var page = await table.QueryAsync(new QueryRequest
            {
                IndexName = DispatchTable.Gsi1Name,
                KeyConditionExpression = "GSI1PK = :pk AND GSI1SK BETWEEN :from AND :to",
                ExpressionAttributeValues = new()
                {
                    [":pk"] = new() { S = keys.Partition("ORDERS") },
                    [":from"] = new() { S = Time(fromUtc) },
                    [":to"] = new() { S = Time(toUtc) }, // "time#id" sorts after "time": the end is excluded
                },
                ExclusiveStartKey = startKey,
            }, cancellationToken);
            orders.AddRange((page.Items ?? []).Select(i => JsonSerializer.Deserialize<PlacedOrder>(i["Data"].S, Json)!));
            startKey = page.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return orders;
    }

    public async Task<PlacedOrder?> UpdateAsync(PlacedOrder order, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        var saved = order with { Version = expectedVersion + 1 };
        var item = Key(OrderPrefix + order.OrderId);
        item["Data"] = new() { S = JsonSerializer.Serialize(saved, Json) };
        item[VersionAttribute] = new() { N = saved.Version.ToString(CultureInfo.InvariantCulture) };
        item[DispatchTable.Gsi1PartitionKey] = new() { S = keys.Partition("ORDERS") };
        item[DispatchTable.Gsi1SortKey] = new() { S = SortKey(order) };
        try
        {
            // An order saved before statuses existed has no Version attribute: it counts as version 1.
            await table.PutItemAsync(new PutItemRequest
            {
                Item = item,
                ConditionExpression = expectedVersion == 1
                    ? "attribute_exists(PK) AND (#version = :expected OR attribute_not_exists(#version))"
                    : "attribute_exists(PK) AND #version = :expected",
                ExpressionAttributeNames = new() { ["#version"] = VersionAttribute },
                ExpressionAttributeValues = new() { [":expected"] = new() { N = expectedVersion.ToString(CultureInfo.InvariantCulture) } },
            }, cancellationToken);
            return saved;
        }
        catch (ConditionalCheckFailedException)
        {
            return null; // changed on another screen, or no such order
        }
    }

    private const string VersionAttribute = "Version";

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static string SortKey(PlacedOrder order) => $"{Time(order.PlacedAtUtc)}#{order.OrderId}";

    private Dictionary<string, AttributeValue> Key(string sortKey) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = sortKey },
    };
}
