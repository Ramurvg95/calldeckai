using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Workflows;

/// <summary>
/// <c>T#{tenant}</c> / <c>TRADECFG#{trade}</c>, one item per trade, stored whole as JSON like the profile. It shares
/// the profile's partition, so one Query with <c>begins_with</c> can load profile and configurations together (AP4).
/// </summary>
public sealed class DynamoTradeConfigurationStore(TenantScopedTable table, TenantKeys keys) : ITradeConfigurationStore
{
    public const string SortKeyPrefix = "TRADECFG#";
    private const string DataAttribute = "Data";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public async Task SaveAsync(TenantTradeConfiguration configuration, CancellationToken cancellationToken = default) =>
        await table.PutItemAsync(new PutItemRequest
        {
            Item = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                [DispatchTable.SortKey] = new() { S = SortKey(configuration.Trade) },
                [DataAttribute] = new() { S = JsonSerializer.Serialize(configuration, Json) },
            },
        }, cancellationToken);

    public async Task<TenantTradeConfiguration?> GetAsync(string trade, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                [DispatchTable.SortKey] = new() { S = SortKey(trade) },
            },
            ConsistentRead = true,
        }, cancellationToken);

        return response.IsItemSet ? Deserialize(response.Item) : null;
    }

    public async Task<IReadOnlyList<TenantTradeConfiguration>> ListAsync(CancellationToken cancellationToken = default)
    {
        var configurations = new List<TenantTradeConfiguration>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var page = await table.QueryAsync(new QueryRequest
            {
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :prefix)",
                ExpressionAttributeValues = new()
                {
                    [":pk"] = new() { S = keys.Tenant },
                    [":prefix"] = new() { S = SortKeyPrefix },
                },
                ConsistentRead = true,
                ExclusiveStartKey = startKey,
            }, cancellationToken);

            configurations.AddRange((page.Items ?? []).Select(Deserialize));
            startKey = page.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return configurations;
    }

    private static string SortKey(string trade) => SortKeyPrefix + trade;

    private static TenantTradeConfiguration Deserialize(Dictionary<string, AttributeValue> item) =>
        JsonSerializer.Deserialize<TenantTradeConfiguration>(item[DataAttribute].S, Json)!;
}
