using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Profiles;

/// <summary>
/// <c>T#{tenant}</c> / <c>PROFILE</c>. The profile is read and written whole, so it is stored as one JSON attribute
/// rather than mapped field by field.
/// </summary>
public sealed class DynamoBusinessProfileStore(TenantScopedTable table, TenantKeys keys) : IBusinessProfileStore
{
    public const string SortKey = "PROFILE";
    private const string DataAttribute = "Data";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken = default) =>
        await table.PutItemAsync(new PutItemRequest
        {
            Item = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                [DispatchTable.SortKey] = new() { S = SortKey },
                [DataAttribute] = new() { S = JsonSerializer.Serialize(profile, Json) },
            },
        }, cancellationToken);

    public async Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                [DispatchTable.SortKey] = new() { S = SortKey },
            },
            ConsistentRead = true,
        }, cancellationToken);

        return response.IsItemSet && response.Item.TryGetValue(DataAttribute, out var data)
            ? JsonSerializer.Deserialize<BusinessProfile>(data.S, Json)
            : null;
    }
}
