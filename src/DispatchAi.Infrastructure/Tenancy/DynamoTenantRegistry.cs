using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Tenancy;

/// <summary>
/// <c>REGISTRY#TENANTS</c> / <c>{tenantId}</c> (tenant-onboarding design O1). One partition: businesses are few, and one
/// Query lists them all. The same item holds the owner count the membership store keeps.
/// </summary>
/// <remarks>
/// Cross-tenant by design, so it takes tenant ids, and it is not a "Store" (the architecture rule that store methods
/// never take a tenant id is about tenant data). It holds only names and counts, and is used only by the admin area
/// and the seed command.
/// </remarks>
public sealed class DynamoTenantRegistry(PlatformTable table, TimeProvider time) : ITenantRegistry
{
    private const string TenantIdAttribute = "TenantId";
    private const string NameAttribute = "Name";
    private const string CreatedAtAttribute = "CreatedAtUtc";
    private const string CreatedByAttribute = "CreatedBy";
    private const string PhoneAttribute = "PhoneNumber";
    private const string TypeAttribute = "BusinessType";

    public async Task CreateAsync(string tenantId, string name, BusinessType type, string createdBy, CancellationToken cancellationToken = default)
    {
        Check(tenantId);
        var item = Key(tenantId);
        item[TypeAttribute] = new() { S = TypeName(type) };
        item[TenantIdAttribute] = new() { S = tenantId };
        item[NameAttribute] = new() { S = name };
        item[CreatedAtAttribute] = new() { S = Now() };
        item[CreatedByAttribute] = new() { S = createdBy };
        item[DynamoMembershipStore.OwnerCountAttribute] = new() { N = "0" };
        try
        {
            // Any existing item means the id is in use, including one made by memberships before registration.
            await table.PutItemAsync(new PutItemRequest { Item = item, ConditionExpression = "attribute_not_exists(PK)" }, cancellationToken);
        }
        catch (ConditionalCheckFailedException)
        {
            throw new TenantExistsException(tenantId);
        }
    }

    public async Task UpsertAsync(string tenantId, string name, BusinessType type, CancellationToken cancellationToken = default)
    {
        Check(tenantId);
        await table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(tenantId),
            UpdateExpression = "SET #tenant = :tenant, #name = :name, #type = :type, #created = if_not_exists(#created, :now)",
            ExpressionAttributeNames = new() { ["#tenant"] = TenantIdAttribute, ["#name"] = NameAttribute, ["#type"] = TypeAttribute, ["#created"] = CreatedAtAttribute },
            ExpressionAttributeValues = new()
            {
                [":tenant"] = new() { S = tenantId }, [":name"] = new() { S = name }, [":type"] = new() { S = TypeName(type) }, [":now"] = new() { S = Now() },
            },
        }, cancellationToken);
    }

    public async Task SetPhoneNumberAsync(string tenantId, string e164, CancellationToken cancellationToken = default)
    {
        Check(tenantId);
        await table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(tenantId),
            UpdateExpression = "SET #phone = :phone",
            ConditionExpression = "attribute_exists(PK)",
            ExpressionAttributeNames = new() { ["#phone"] = PhoneAttribute },
            ExpressionAttributeValues = new() { [":phone"] = new() { S = e164 } },
        }, cancellationToken);
    }

    public async Task<TenantRecord?> GetAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        Check(tenantId);
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(tenantId), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet ? Record(response.Item) : null;
    }

    public async Task<IReadOnlyList<TenantRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        var records = new List<TenantRecord>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var response = await table.QueryAsync(new QueryRequest
            {
                KeyConditionExpression = "PK = :pk",
                ExpressionAttributeValues = new() { [":pk"] = new() { S = PlatformTable.TenantRegistryKey } },
                ExclusiveStartKey = startKey,
            }, cancellationToken);
            records.AddRange((response.Items ?? []).Select(Record));
            startKey = response.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return [.. records.OrderBy(r => r.Name ?? r.TenantId, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.TenantId, StringComparer.Ordinal)];
    }

    internal static Dictionary<string, AttributeValue> Key(string tenantId) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = PlatformTable.TenantRegistryKey },
        [DispatchTable.SortKey] = new() { S = tenantId },
    };

    private static TenantRecord Record(Dictionary<string, AttributeValue> item) => new(
        item[DispatchTable.SortKey].S,
        item.TryGetValue(NameAttribute, out var name) ? name.S : null,
        item.TryGetValue(CreatedAtAttribute, out var at) ? DateTimeOffset.Parse(at.S, CultureInfo.InvariantCulture) : null,
        item.TryGetValue(CreatedByAttribute, out var by) ? by.S : null,
        item.TryGetValue(DynamoMembershipStore.OwnerCountAttribute, out var owners) ? int.Parse(owners.N, CultureInfo.InvariantCulture) : 0,
        item.TryGetValue(PhoneAttribute, out var phone) ? phone.S : null,
        item.TryGetValue(TypeAttribute, out var type) && type.S == TypeName(BusinessType.Restaurant) ? BusinessType.Restaurant : BusinessType.HomeServices);

    private static string TypeName(BusinessType type) => type == BusinessType.Restaurant ? "restaurant" : "home_services";

    private static void Check(string tenantId)
    {
        if (!TenantContext.IsValidTenantId(tenantId))
        {
            throw new ArgumentException($"'{tenantId}' is not a valid tenant id.", nameof(tenantId));
        }
    }

    private string Now() => time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
}
