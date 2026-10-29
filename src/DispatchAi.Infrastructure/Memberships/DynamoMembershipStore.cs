using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Memberships;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Memberships;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Memberships;

/// <summary>
/// One platform item per user and business: <c>USER#{subject}</c> / <c>MEMBER#{tenantId}</c>. Querying the user's
/// partition lists all their businesses in one request (AP3). Removal keeps the item but marks it inactive, so
/// the access history is not lost.
/// </summary>
public sealed class DynamoMembershipStore(PlatformTable table, ITenantContext tenant, TimeProvider time) : IMembershipStore
{
    private const string MemberPrefix = "MEMBER#";

    public async Task<IReadOnlyList<Membership>> GetActiveMembershipsAsync(string identitySubject, CancellationToken cancellationToken)
    {
        // A subject that could never have been stored has no memberships; never build a key from it.
        if (Membership.ValidateIdentitySubject(identitySubject) is not null)
        {
            return [];
        }

        var memberships = new List<Membership>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var page = await table.QueryAsync(new QueryRequest
            {
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :member)",
                FilterExpression = "Active = :active",
                ExpressionAttributeValues = new()
                {
                    [":pk"] = new AttributeValue(UserKey(identitySubject)),
                    [":member"] = new AttributeValue(MemberPrefix),
                    [":active"] = new AttributeValue { BOOL = true },
                },
                ConsistentRead = true,
                ExclusiveStartKey = startKey,
            }, cancellationToken);

            memberships.AddRange((page.Items ?? []).Select(item => new Membership(
                identitySubject,
                new TenantId(Guid.Parse(item["TenantId"].S)),
                Enum.Parse<MembershipRole>(item["Role"].S))));

            startKey = page.LastEvaluatedKey is { Count: > 0 } next ? next : null;
        }
        while (startKey is not null);

        return memberships;
    }

    public Task AddToCurrentTenantAsync(string identitySubject, MembershipRole role, CancellationToken cancellationToken)
    {
        RequireValidSubject(identitySubject);
        var tenantId = tenant.TenantId.ToString();

        return table.PutItemAsync(new PutItemRequest
        {
            Item = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(UserKey(identitySubject)),
                [DispatchTable.SortKey] = new AttributeValue(MemberPrefix + tenantId),
                ["TenantId"] = new AttributeValue(tenantId),
                ["Role"] = new AttributeValue(role.ToString()),
                ["Active"] = new AttributeValue { BOOL = true },
                ["UpdatedAt"] = new AttributeValue(time.GetUtcNow().ToString("O")),
            },
        }, cancellationToken);
    }

    public async Task<bool> RemoveFromCurrentTenantAsync(string identitySubject, CancellationToken cancellationToken)
    {
        RequireValidSubject(identitySubject);
        var tenantId = tenant.TenantId.ToString();

        try
        {
            await table.UpdateItemAsync(new UpdateItemRequest
            {
                Key = new()
                {
                    [DispatchTable.PartitionKey] = new AttributeValue(UserKey(identitySubject)),
                    [DispatchTable.SortKey] = new AttributeValue(MemberPrefix + tenantId),
                },
                UpdateExpression = "SET Active = :inactive, UpdatedAt = :now",
                ConditionExpression = "Active = :active",
                ExpressionAttributeValues = new()
                {
                    [":inactive"] = new AttributeValue { BOOL = false },
                    [":active"] = new AttributeValue { BOOL = true },
                    [":now"] = new AttributeValue(time.GetUtcNow().ToString("O")),
                },
            }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    private static void RequireValidSubject(string identitySubject)
    {
        if (Membership.ValidateIdentitySubject(identitySubject) is { } error)
        {
            throw new ArgumentException(error.Message, nameof(identitySubject));
        }
    }

    private static string UserKey(string identitySubject) => $"USER#{identitySubject}";
}
