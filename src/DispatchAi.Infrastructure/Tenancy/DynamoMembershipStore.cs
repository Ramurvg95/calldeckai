using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Tenancy;

/// <summary>
/// Memberships as platform items (AP3, tenant-onboarding design O1):
/// <list type="bullet">
/// <item><c>USER#{sub}</c> / <c>MEMBER#{tenantId}</c>: the user's side; one Query lists a user's businesses.</item>
/// <item><c>TENANT#{tenantId}</c> / <c>MEMBER#{sub}</c>: the business's side; one Query lists its members.</item>
/// <item><c>REGISTRY#TENANTS</c> / <c>{tenantId}</c> <c>OwnerCount</c>: kept in the same transaction, so the last owner
/// cannot be removed even by two removals at once.</item>
/// </list>
/// The business's keys are built from the tenant context only, never from a request value.
/// </summary>
public sealed class DynamoMembershipStore(PlatformTable table, ITenantContext tenant, TimeProvider time) : IMembershipStore
{
    private const string MemberPrefix = "MEMBER#";
    private const string TenantIdAttribute = "TenantId";
    private const string ActiveAttribute = "Active";
    private const string RoleAttribute = "Role";
    private const string SubAttribute = "Sub";
    private const string EmailAttribute = "Email";
    private const string JoinedAtAttribute = "JoinedAtUtc";
    internal const string OwnerCountAttribute = "OwnerCount";

    /// <summary>Attempts when a concurrent change to the same membership makes a transaction's condition fail.</summary>
    private const int Attempts = 3;

    private sealed record UserSide(bool Active, MemberRole? Role)
    {
        public bool CountsAsOwner => Active && Role == MemberRole.Owner;
    }

    public Task AddMemberAsync(string userSub, MemberRole role, string? email, CancellationToken cancellationToken = default) =>
        AddMemberAsync(userSub, role, email, [], cancellationToken);

    /// <summary>
    /// As <see cref="AddMemberAsync(string, MemberRole, string?, CancellationToken)"/>, with more writes in the same
    /// transaction: accepting an invitation (tenant-onboarding design O4). They come first in the transaction.
    /// </summary>
    /// <exception cref="TransactionCanceledException">One of <paramref name="alsoWrite"/>'s conditions failed; nothing changed.</exception>
    internal async Task AddMemberAsync(string userSub, MemberRole role, string? email, IReadOnlyList<TransactWriteItem> alsoWrite, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var previous = await ReadUserSideAsync(userSub, cancellationToken);
            var delta = (role == MemberRole.Owner ? 1 : 0) - (previous?.CountsAsOwner == true ? 1 : 0);

            var userPut = new Put
            {
                Item = new Dictionary<string, AttributeValue>
                {
                    [DispatchTable.PartitionKey] = new() { S = UserKey(userSub) },
                    [DispatchTable.SortKey] = new() { S = MemberPrefix + TenantId },
                    [TenantIdAttribute] = new() { S = TenantId },
                    [ActiveAttribute] = new() { BOOL = true },
                    [RoleAttribute] = new() { S = RoleName(role) },
                },
            };
            Unchanged(userPut, previous);

            var memberUpdate = new Update
            {
                Key = BusinessMemberKey(userSub),
                UpdateExpression = "SET #sub = :sub, #role = :role, #active = :true, #joined = if_not_exists(#joined, :now)" + (email is null ? "" : ", #email = :email"),
                ExpressionAttributeNames = new()
                {
                    ["#sub"] = SubAttribute,
                    ["#role"] = RoleAttribute,
                    ["#active"] = ActiveAttribute,
                    ["#joined"] = JoinedAtAttribute,
                },
                ExpressionAttributeValues = new()
                {
                    [":sub"] = new() { S = userSub },
                    [":role"] = new() { S = RoleName(role) },
                    [":true"] = new() { BOOL = true },
                    [":now"] = new() { S = Now() },
                },
            };
            if (email is not null)
            {
                memberUpdate.ExpressionAttributeNames["#email"] = EmailAttribute;
                memberUpdate.ExpressionAttributeValues[":email"] = new() { S = email };
            }

            var items = new List<TransactWriteItem>(alsoWrite) { new() { Put = userPut }, new() { Update = memberUpdate } };
            if (delta != 0)
            {
                items.Add(new() { Update = OwnerCountChange(delta, guardLastOwner: false) });
            }

            try
            {
                await table.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = items }, cancellationToken);
                return;
            }
            catch (TransactionCanceledException ex) when (attempt < Attempts && !Enumerable.Range(0, alsoWrite.Count).Any(i => Failed(ex, i)))
            {
                // The membership changed since it was read: read it again.
            }
        }
    }

    /// <summary>Adds an owner with no known email, as <see cref="MembershipStoreExtensions"/> does for the interface.</summary>
    public Task AddMemberAsync(string userSub, CancellationToken cancellationToken = default) =>
        AddMemberAsync(userSub, MemberRole.Owner, null, cancellationToken);

    public async Task<bool> DeactivateMemberAsync(string userSub, CancellationToken cancellationToken = default) =>
        await DeactivateAsync(userSub, guardLastOwner: false, cancellationToken) != MemberRemoval.NotFound;

    public async Task<MemberRemoval> RemoveMemberAsync(string userSub, CancellationToken cancellationToken = default) =>
        await DeactivateAsync(userSub, guardLastOwner: true, cancellationToken);

    private async Task<MemberRemoval> DeactivateAsync(string userSub, bool guardLastOwner, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var previous = await ReadUserSideAsync(userSub, cancellationToken);
            if (previous is null)
            {
                return MemberRemoval.NotFound;
            }

            if (!previous.Active)
            {
                return MemberRemoval.Removed;
            }

            if (previous.Role is null)
            {
                // Made before roles: complete it first, so it is counted and has its business-side item.
                await CompleteLegacyMembershipAsync(userSub, cancellationToken);
                continue;
            }

            var userUpdate = new Update
            {
                Key = UserMemberKey(userSub),
                UpdateExpression = "SET #active = :false",
                ConditionExpression = "#active = :true AND #role = :role",
                ExpressionAttributeNames = new() { ["#active"] = ActiveAttribute, ["#role"] = RoleAttribute },
                ExpressionAttributeValues = new()
                {
                    [":false"] = new() { BOOL = false },
                    [":true"] = new() { BOOL = true },
                    [":role"] = new() { S = RoleName(previous.Role.Value) },
                },
            };
            var memberUpdate = new Update
            {
                Key = BusinessMemberKey(userSub),
                UpdateExpression = "SET #active = :false",
                ExpressionAttributeNames = new() { ["#active"] = ActiveAttribute },
                ExpressionAttributeValues = new() { [":false"] = new() { BOOL = false } },
            };
            var items = new List<TransactWriteItem> { new() { Update = userUpdate }, new() { Update = memberUpdate } };
            if (previous.CountsAsOwner)
            {
                items.Add(new() { Update = OwnerCountChange(-1, guardLastOwner) });
            }

            try
            {
                await table.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = items }, cancellationToken);
                return MemberRemoval.Removed;
            }
            catch (TransactionCanceledException ex) when (guardLastOwner && Failed(ex, index: 2))
            {
                return MemberRemoval.LastOwner;
            }
            catch (TransactionCanceledException) when (attempt < Attempts)
            {
                // Changed since it was read: read it again.
            }
        }
    }

    public async Task CompleteLegacyMembershipAsync(string userSub, CancellationToken cancellationToken = default)
    {
        var previous = await ReadUserSideAsync(userSub, cancellationToken);
        if (previous is not { Active: true, Role: null })
        {
            return;
        }

        var items = new List<TransactWriteItem>
        {
            new()
            {
                Update = new Update
                {
                    Key = UserMemberKey(userSub),
                    UpdateExpression = "SET #role = :owner",
                    ConditionExpression = "attribute_not_exists(#role) AND #active = :true",
                    ExpressionAttributeNames = new() { ["#role"] = RoleAttribute, ["#active"] = ActiveAttribute },
                    ExpressionAttributeValues = new() { [":owner"] = new() { S = RoleName(MemberRole.Owner) }, [":true"] = new() { BOOL = true } },
                },
            },
            new()
            {
                Put = new Put
                {
                    Item = new Dictionary<string, AttributeValue>(BusinessMemberKey(userSub))
                    {
                        [SubAttribute] = new() { S = userSub },
                        [RoleAttribute] = new() { S = RoleName(MemberRole.Owner) },
                        [ActiveAttribute] = new() { BOOL = true },
                    },
                    ConditionExpression = "attribute_not_exists(PK)",
                },
            },
            new() { Update = OwnerCountChange(1, guardLastOwner: false) },
        };

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = items }, cancellationToken);
        }
        catch (TransactionCanceledException)
        {
            // Completed by a concurrent request, or changed meanwhile: nothing more to do.
        }
    }

    public async Task<IReadOnlyList<string>> ListActiveTenantIdsAsync(string userSub, CancellationToken cancellationToken = default) =>
        [.. (await ListActiveMembershipsAsync(userSub, cancellationToken)).Select(m => m.TenantId)];

    public async Task<IReadOnlyList<Membership>> ListActiveMembershipsAsync(string userSub, CancellationToken cancellationToken = default)
    {
        var items = await QueryActiveAsync(UserKey(userSub), cancellationToken);
        return [.. items.Select(i => new Membership(i[TenantIdAttribute].S, i.TryGetValue(RoleAttribute, out var role) ? ParseRole(role.S) : null))];
    }

    public async Task<IReadOnlyList<BusinessMember>> ListMembersAsync(CancellationToken cancellationToken = default)
    {
        var items = await QueryActiveAsync(PlatformTable.TenantPrefix + TenantId, cancellationToken);
        return
        [
            .. items.Select(i => new BusinessMember(
                i[SubAttribute].S,
                ParseRole(i[RoleAttribute].S),
                i.TryGetValue(EmailAttribute, out var email) ? email.S : null,
                i.TryGetValue(JoinedAtAttribute, out var joined) ? DateTimeOffset.Parse(joined.S, CultureInfo.InvariantCulture) : null)),
        ];
    }

    private async Task<List<Dictionary<string, AttributeValue>>> QueryActiveAsync(string partitionKey, CancellationToken cancellationToken)
    {
        var items = new List<Dictionary<string, AttributeValue>>();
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
                    [":pk"] = new() { S = partitionKey },
                    [":member"] = new() { S = MemberPrefix },
                    [":active"] = new() { BOOL = true },
                },
                ExclusiveStartKey = startKey,
                ConsistentRead = true,
            }, cancellationToken);

            items.AddRange(response.Items ?? []);
            startKey = response.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return items;
    }

    private async Task<UserSide?> ReadUserSideAsync(string userSub, CancellationToken cancellationToken)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = UserMemberKey(userSub), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet)
        {
            return null;
        }

        var item = response.Item;
        return new UserSide(item[ActiveAttribute].BOOL == true, item.TryGetValue(RoleAttribute, out var role) ? ParseRole(role.S) : null);
    }

    /// <summary>The put applies only if the user's side is still as it was read.</summary>
    private static void Unchanged(Put put, UserSide? previous)
    {
        if (previous is null)
        {
            put.ConditionExpression = "attribute_not_exists(PK)";
            return;
        }

        put.ExpressionAttributeNames = new() { ["#active"] = ActiveAttribute, ["#role"] = RoleAttribute };
        put.ExpressionAttributeValues = new() { [":wasActive"] = new() { BOOL = previous.Active } };
        if (previous.Role is { } role)
        {
            put.ConditionExpression = "#active = :wasActive AND #role = :wasRole";
            put.ExpressionAttributeValues[":wasRole"] = new() { S = RoleName(role) };
        }
        else
        {
            put.ConditionExpression = "#active = :wasActive AND attribute_not_exists(#role)";
        }
    }

    /// <summary>Changes the business's owner count; with the guard, only while another owner remains.</summary>
    private Update OwnerCountChange(int delta, bool guardLastOwner)
    {
        var update = new Update
        {
            Key = DynamoTenantRegistry.Key(TenantId),
            UpdateExpression = "SET #tenant = :tenant ADD #owners :delta",
            ExpressionAttributeNames = new() { ["#tenant"] = TenantIdAttribute, ["#owners"] = OwnerCountAttribute },
            ExpressionAttributeValues = new()
            {
                [":tenant"] = new() { S = TenantId },
                [":delta"] = new() { N = delta.ToString(CultureInfo.InvariantCulture) },
            },
        };
        if (guardLastOwner)
        {
            update.ConditionExpression = "#owners > :one";
            update.ExpressionAttributeValues[":one"] = new() { N = "1" };
        }

        return update;
    }

    private static bool Failed(TransactionCanceledException ex, int index) =>
        ex.CancellationReasons is { } reasons && reasons.Count > index && reasons[index].Code == "ConditionalCheckFailed";

    private string Now() => time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);

    internal static string RoleName(MemberRole role) => role == MemberRole.Owner ? "owner" : "staff";

    internal static MemberRole ParseRole(string name) => name switch
    {
        "owner" => MemberRole.Owner,
        "staff" => MemberRole.Staff,
        _ => throw new InvalidDataException($"Unknown member role '{name}'."),
    };

    /// <summary>The current tenant: every key of the business's side is built from it, never from a request value.</summary>
    private string TenantId => tenant.TenantId;

    private Dictionary<string, AttributeValue> UserMemberKey(string userSub) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = UserKey(userSub) },
        [DispatchTable.SortKey] = new() { S = MemberPrefix + TenantId },
    };

    private Dictionary<string, AttributeValue> BusinessMemberKey(string userSub) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = PlatformTable.TenantPrefix + TenantId },
        [DispatchTable.SortKey] = new() { S = MemberPrefix + CheckedSub(userSub) },
    };

    private static string UserKey(string userSub) => PlatformTable.UserPrefix + CheckedSub(userSub);

    // '#' separates key segments; a sub containing it could name another user's partition.
    private static string CheckedSub(string userSub)
    {
        if (string.IsNullOrWhiteSpace(userSub) || userSub.Length > 256 || userSub.Contains('#'))
        {
            throw new ArgumentException("A user sub must be non-empty, at most 256 characters and must not contain '#'.", nameof(userSub));
        }

        return userSub;
    }
}
