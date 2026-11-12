using System.Globalization;
using System.Text.Json;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Ordering;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Ordering;

/// <summary>
/// <c>T#{tenant}</c> / <c>ORDERSESSION#{conversationId}</c> (phone-ordering design P3): the call's order as one JSON
/// document with a version for conditional saves, removed by TTL a day later.
/// </summary>
public sealed class DynamoOrderSessionStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : IOrderSessionStore
{
    private const string SortKeyPrefix = "ORDERSESSION#";
    private const string DataAttribute = "Data";
    private const string VersionAttribute = "Version";
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<StoredOrderSession?> GetAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(conversationId), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet
            ? new StoredOrderSession(JsonSerializer.Deserialize<OrderSession>(response.Item[DataAttribute].S, Json)!, long.Parse(response.Item[VersionAttribute].N, CultureInfo.InvariantCulture))
            : null;
    }

    public async Task<bool> SaveAsync(string conversationId, OrderSession session, long expectedVersion, CancellationToken cancellationToken = default)
    {
        var item = Key(conversationId);
        item[DataAttribute] = new() { S = JsonSerializer.Serialize(session, Json) };
        item[VersionAttribute] = new() { N = (expectedVersion + 1).ToString(CultureInfo.InvariantCulture) };
        item[DispatchTable.TimeToLiveAttribute] = new() { N = (time.GetUtcNow() + KeptFor).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) };
        var request = new PutItemRequest
        {
            Item = item,
            ConditionExpression = expectedVersion == 0 ? "attribute_not_exists(PK)" : "#v = :expected",
        };
        if (expectedVersion != 0)
        {
            request.ExpressionAttributeNames = new() { ["#v"] = VersionAttribute };
            request.ExpressionAttributeValues = new() { [":expected"] = new() { N = expectedVersion.ToString(CultureInfo.InvariantCulture) } };
        }

        try
        {
            await table.PutItemAsync(request, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    private Dictionary<string, AttributeValue> Key(string conversationId) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = SortKeyPrefix + conversationId },
    };
}
