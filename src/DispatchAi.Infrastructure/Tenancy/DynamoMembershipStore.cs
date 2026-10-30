using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Tenancy;

/// <summary><c>USER#{sub}</c> / <c>MEMBER#{tenantId}</c> platform items; one Query lists a user's tenants (AP3).</summary>
public sealed class DynamoMembershipStore(PlatformTable table, ITenantContext tenant) : IMembershipStore
{
    private const string MemberPrefix = "MEMBER#";
    private const string TenantIdAttribute = "TenantId";
    private const string ActiveAttribute = "Active";

    public async Task AddMemberAsync(string userSub, CancellationToken cancellationToken = default)
    {
        var tenantId = tenant.TenantId;
        await table.PutItemAsync(new PutItemRequest
        {
            Item = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = UserKey(userSub) },
                [DispatchTable.SortKey] = new() { S = MemberPrefix + tenantId },
                [TenantIdAttribute] = new() { S = tenantId },
                [ActiveAttribute] = new() { BOOL = true },
            },
        }, cancellationToken);
    }

    public async Task<bool> DeactivateMemberAsync(string userSub, CancellationToken cancellationToken = default)
    {
        try
        {
            await table.UpdateItemAsync(new UpdateItemRequest
            {
                Key = new Dictionary<string, AttributeValue>
                {
                    [DispatchTable.PartitionKey] = new() { S = UserKey(userSub) },
                    [DispatchTable.SortKey] = new() { S = MemberPrefix + tenant.TenantId },
                },
                UpdateExpression = "SET #active = :inactive",
                ConditionExpression = "attribute_exists(#pk)",
                ExpressionAttributeNames = new() { ["#active"] = ActiveAttribute, ["#pk"] = DispatchTable.PartitionKey },
                ExpressionAttributeValues = new() { [":inactive"] = new() { BOOL = false } },
            }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> ListActiveTenantIdsAsync(string userSub, CancellationToken cancellationToken = default)
    {
        var tenantIds = new List<string>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var response = await table.QueryAsync(new QueryRequest
            {
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :member)",
                FilterExpression = "#active = :active",
                ExpressionAttributeNames = new() { ["#active"] = ActiveAttribute },
                ExpressionAttributeValues = new()
                {
                    [":pk"] = new() { S = UserKey(userSub) },
                    [":member"] = new() { S = MemberPrefix },
                    [":active"] = new() { BOOL = true },
                },
                ExclusiveStartKey = startKey,
            }, cancellationToken);

            tenantIds.AddRange((response.Items ?? []).Select(i => i[TenantIdAttribute].S));
            startKey = response.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return tenantIds;
    }

    private static string UserKey(string userSub)
    {
        // '#' separates key segments; a sub containing it could name another user's partition.
        if (string.IsNullOrWhiteSpace(userSub) || userSub.Length > 256 || userSub.Contains('#'))
        {
            throw new ArgumentException("A user sub must be non-empty, at most 256 characters and must not contain '#'.", nameof(userSub));
        }

        return PlatformTable.UserPrefix + userSub;
    }
}
