using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Profiles;

/// <summary>
/// <c>T#{tenant}</c> / <c>PROFILE</c>. The profile is read and written whole, so it is stored as one JSON attribute
/// rather than mapped field by field. <c>Version</c>, <c>UpdatedAtUtc</c> and <c>UpdatedBy</c> sit beside it
/// (business-settings design S1); an item without <c>Version</c> is version 0.
/// </summary>
public sealed class DynamoBusinessProfileStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : IBusinessProfileStore
{
    public const string SortKey = "PROFILE";
    private const string DataAttribute = "Data";
    private const string VersionAttribute = "Version";
    private const string UpdatedAtAttribute = "UpdatedAtUtc";
    private const string UpdatedByAttribute = "UpdatedBy";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // One atomic update: ADD treats a missing Version as 0, so the seed never needs to read first.
    public async Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken = default) =>
        await table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(),
            // Data is a DynamoDB reserved word, so every name goes through a placeholder.
            UpdateExpression = "SET #data = :data, #at = :now REMOVE #by ADD #version :one",
            ExpressionAttributeNames = new Dictionary<string, string>
            {
                ["#data"] = DataAttribute,
                ["#at"] = UpdatedAtAttribute,
                ["#by"] = UpdatedByAttribute,
                ["#version"] = VersionAttribute,
            },
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":data"] = new() { S = JsonSerializer.Serialize(profile, Json) },
                [":now"] = new() { S = Now() },
                [":one"] = new() { N = "1" },
            },
        }, cancellationToken);

    public async Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken = default) =>
        (await GetSavedAsync(cancellationToken))?.Profile;

    public async Task<SavedProfile?> GetSavedAsync(CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet || !response.Item.TryGetValue(DataAttribute, out var data))
        {
            return null;
        }

        var item = response.Item;
        return new SavedProfile(
            JsonSerializer.Deserialize<BusinessProfile>(data.S, Json)!,
            item.TryGetValue(VersionAttribute, out var version) ? long.Parse(version.N, CultureInfo.InvariantCulture) : 0,
            item.TryGetValue(UpdatedAtAttribute, out var at) ? DateTimeOffset.Parse(at.S, CultureInfo.InvariantCulture) : null,
            item.TryGetValue(UpdatedByAttribute, out var by) ? by.S : null);
    }

    public async Task<SavedProfile> ReplaceAsync(BusinessProfile profile, long expectedVersion, string updatedBy, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(updatedBy);
        var now = time.GetUtcNow();
        var item = Key();
        item[DataAttribute] = new() { S = JsonSerializer.Serialize(profile, Json) };
        item[VersionAttribute] = new() { N = (expectedVersion + 1).ToString(CultureInfo.InvariantCulture) };
        item[UpdatedAtAttribute] = new() { S = now.ToString("O", CultureInfo.InvariantCulture) };
        item[UpdatedByAttribute] = new() { S = updatedBy };

        // The item must exist: settings are edited, never created, from the dashboard.
        var request = new PutItemRequest
        {
            Item = item,
            ConditionExpression = expectedVersion == 0
                ? $"attribute_exists({DispatchTable.PartitionKey}) AND attribute_not_exists(#version)"
                : "#version = :expected",
            ExpressionAttributeNames = new Dictionary<string, string> { ["#version"] = VersionAttribute },
        };
        if (expectedVersion != 0)
        {
            request.ExpressionAttributeValues = new() { [":expected"] = new() { N = expectedVersion.ToString(CultureInfo.InvariantCulture) } };
        }

        try
        {
            await table.PutItemAsync(request, cancellationToken);
        }
        catch (ConditionalCheckFailedException)
        {
            throw new ProfileVersionConflictException(expectedVersion);
        }

        return new SavedProfile(profile, expectedVersion + 1, now, updatedBy);
    }

    private string Now() => time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);

    private Dictionary<string, AttributeValue> Key() => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = SortKey },
    };
}
