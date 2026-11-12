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
        item[DispatchTable.Gsi1SortKey] = new() { S = $"{order.PlacedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)}#{order.OrderId}" };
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

    private Dictionary<string, AttributeValue> Key(string sortKey) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = sortKey },
    };
}
