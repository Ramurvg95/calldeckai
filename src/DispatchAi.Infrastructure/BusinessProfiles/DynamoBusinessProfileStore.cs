using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.BusinessProfiles;
using DispatchAi.Domain.BusinessProfiles;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.BusinessProfiles;

/// <summary>
/// Stores the profile as one JSON document in the tenant's <c>PROFILE</c> item (access pattern AP4). A profile is
/// always read and written whole, so a single document is simpler than one attribute per field and easier to evolve.
/// </summary>
public sealed class DynamoBusinessProfileStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : IBusinessProfileStore
{
    private const string SortKey = "PROFILE";
    private const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken)
    {
        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = Key(),
            ConsistentRead = true,
        }, cancellationToken);

        return response.Item is { Count: > 0 } item && item.TryGetValue("Profile", out var json)
            ? JsonSerializer.Deserialize<BusinessProfile>(json.S, s_json)
            : null;
    }

    public Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken)
    {
        var item = Key();
        item["Profile"] = new AttributeValue(JsonSerializer.Serialize(profile, s_json));
        item["SchemaVersion"] = new AttributeValue { N = SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        item["UpdatedAt"] = new AttributeValue(time.GetUtcNow().ToString("O"));

        return table.PutItemAsync(new PutItemRequest { Item = item }, cancellationToken);
    }

    private Dictionary<string, AttributeValue> Key() => new()
    {
        [DispatchTable.PartitionKey] = new AttributeValue(keys.Partition),
        [DispatchTable.SortKey] = new AttributeValue(SortKey),
    };
}
