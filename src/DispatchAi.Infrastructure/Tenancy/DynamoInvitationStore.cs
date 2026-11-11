using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Tenancy;

/// <summary>
/// Invitations as two platform items, always changed together (tenant-onboarding design O1):
/// <list type="bullet">
/// <item><c>INVITE#{sha256(code)}</c> / <c>INVITE</c>: the lookup by code; deleted when the code is replaced or revoked,
/// and removed by TTL 30 days after it expires.</item>
/// <item><c>TENANT#{tenantId}</c> / <c>INVITE#{inviteId}</c>: the business's record, listed on its Team page; its keys
/// come from the tenant context only.</item>
/// </list>
/// Expiry is checked against <c>ExpiresAtMs</c>, never left to TTL (DynamoDB deletes expired items late).
/// </summary>
public sealed class DynamoInvitationStore(PlatformTable table, ITenantContext tenant, DynamoMembershipStore memberships) : IInvitationStore
{
    private const string LookupSortKey = "INVITE";
    private const string InvitePrefix = "INVITE#";
    private const string TenantIdAttribute = "TenantId";
    private const string InviteIdAttribute = "InviteId";
    private const string EmailAttribute = "Email";
    private const string RoleAttribute = "Role";
    private const string StatusAttribute = "Status";
    private const string SentAtAttribute = "SentAtUtc";
    private const string ExpiresAtMsAttribute = "ExpiresAtMs";
    private const string CreatedByAttribute = "CreatedBy";
    private const string EmailSentAttribute = "EmailSent";
    private const string CodeHashAttribute = "CodeHash";
    private const string AcceptedAtAttribute = "AcceptedAtUtc";
    private const string AcceptedByAttribute = "AcceptedBy";

    private static readonly TimeSpan LookupKeptAfterExpiry = TimeSpan.FromDays(30);

    public async Task CreateAsync(Invitation invitation, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        var record = RecordKey(invitation.InviteId);
        record[EmailAttribute] = new() { S = invitation.Email };
        record[RoleAttribute] = new() { S = DynamoMembershipStore.RoleName(invitation.Role) };
        record[StatusAttribute] = new() { S = Status(InvitationStatus.Pending) };
        record[SentAtAttribute] = new() { S = Iso(invitation.SentAtUtc) };
        record[ExpiresAtMsAttribute] = Ms(invitation.ExpiresAtUtc);
        record[CreatedByAttribute] = new() { S = invitation.CreatedBy };
        record[EmailSentAttribute] = new() { BOOL = false };
        record[CodeHashAttribute] = new() { S = invitation.CodeHash };

        await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new() { Put = new Put { Item = record, ConditionExpression = "attribute_not_exists(PK)" } },
                new() { Put = new Put { Item = Lookup(invitation, invitation.CodeHash, invitation.ExpiresAtUtc), ConditionExpression = "attribute_not_exists(PK)" } },
            ],
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<Invitation>> ListAsync(CancellationToken cancellationToken = default)
    {
        var invitations = new List<Invitation>();
        Dictionary<string, AttributeValue>? startKey = null;
        do
        {
            var response = await table.QueryAsync(new QueryRequest
            {
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :invite)",
                ExpressionAttributeValues = new() { [":pk"] = new() { S = TenantPartition }, [":invite"] = new() { S = InvitePrefix } },
                ExclusiveStartKey = startKey,
                ConsistentRead = true,
            }, cancellationToken);
            invitations.AddRange((response.Items ?? []).Select(Record));
            startKey = response.LastEvaluatedKey is { Count: > 0 } last ? last : null;
        }
        while (startKey is not null);

        return invitations;
    }

    public async Task<Invitation?> GetAsync(string inviteId, CancellationToken cancellationToken = default)
    {
        if (!IsInviteId(inviteId))
        {
            return null;
        }

        var response = await table.GetItemAsync(new GetItemRequest { Key = RecordKey(inviteId), ConsistentRead = true }, cancellationToken);
        return response.IsItemSet ? Record(response.Item) : null;
    }

    public async Task<bool> ReplaceCodeAsync(Invitation invitation, string newCodeHash, DateTimeOffset sentAtUtc, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems =
                [
                    new()
                    {
                        Update = new Update
                        {
                            Key = RecordKey(invitation.InviteId),
                            UpdateExpression = "SET #hash = :new, #sent = :sent, #expires = :expires, #emailSent = :false",
                            ConditionExpression = "#status = :pending AND #hash = :old",
                            ExpressionAttributeNames = new()
                            {
                                ["#hash"] = CodeHashAttribute, ["#sent"] = SentAtAttribute, ["#expires"] = ExpiresAtMsAttribute,
                                ["#emailSent"] = EmailSentAttribute, ["#status"] = StatusAttribute,
                            },
                            ExpressionAttributeValues = new()
                            {
                                [":new"] = new() { S = newCodeHash }, [":old"] = new() { S = invitation.CodeHash }, [":sent"] = new() { S = Iso(sentAtUtc) },
                                [":expires"] = Ms(expiresAtUtc), [":false"] = new() { BOOL = false }, [":pending"] = new() { S = Status(InvitationStatus.Pending) },
                            },
                        },
                    },
                    new() { Delete = new Delete { Key = LookupKey(invitation.CodeHash) } },
                    new() { Put = new Put { Item = Lookup(invitation, newCodeHash, expiresAtUtc), ConditionExpression = "attribute_not_exists(PK)" } },
                ],
            }, cancellationToken);
            return true;
        }
        catch (TransactionCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> RevokeAsync(Invitation invitation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems =
                [
                    new()
                    {
                        Update = new Update
                        {
                            Key = RecordKey(invitation.InviteId),
                            UpdateExpression = "SET #status = :revoked",
                            ConditionExpression = "#status = :pending",
                            ExpressionAttributeNames = new() { ["#status"] = StatusAttribute },
                            ExpressionAttributeValues = new() { [":revoked"] = new() { S = Status(InvitationStatus.Revoked) }, [":pending"] = new() { S = Status(InvitationStatus.Pending) } },
                        },
                    },
                    new() { Delete = new Delete { Key = LookupKey(invitation.CodeHash) } },
                ],
            }, cancellationToken);
            return true;
        }
        catch (TransactionCanceledException)
        {
            return false;
        }
    }

    public async Task SetEmailSentAsync(string inviteId, bool sent, CancellationToken cancellationToken = default) =>
        await table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = RecordKey(inviteId),
            UpdateExpression = "SET #emailSent = :sent",
            ConditionExpression = "attribute_exists(PK)",
            ExpressionAttributeNames = new() { ["#emailSent"] = EmailSentAttribute },
            ExpressionAttributeValues = new() { [":sent"] = new() { BOOL = sent } },
        }, cancellationToken);

    public async Task<InvitationLookup?> FindAsync(string codeHash, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = LookupKey(codeHash), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet)
        {
            return null;
        }

        var item = response.Item;
        return new InvitationLookup(
            item[TenantIdAttribute].S,
            item[InviteIdAttribute].S,
            item[EmailAttribute].S,
            DynamoMembershipStore.ParseRole(item[RoleAttribute].S),
            ParseStatus(item[StatusAttribute].S),
            FromMs(item[ExpiresAtMsAttribute]));
    }

    public async Task AcceptAsync(string codeHash, InvitationLookup lookup, string userSub, MemberRole role, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (lookup.TenantId != tenant.TenantId)
        {
            throw new InvalidOperationException("Set the invitation's tenant before accepting it.");
        }

        var pending = new Dictionary<string, AttributeValue> { [":pending"] = new() { S = Status(InvitationStatus.Pending) }, [":now"] = Ms(now) };
        var claim = new List<TransactWriteItem>
        {
            new()
            {
                Update = new Update
                {
                    Key = LookupKey(codeHash),
                    UpdateExpression = "SET #status = :accepted",
                    ConditionExpression = "#status = :pending AND #expires > :now",
                    ExpressionAttributeNames = new() { ["#status"] = StatusAttribute, ["#expires"] = ExpiresAtMsAttribute },
                    ExpressionAttributeValues = new(pending) { [":accepted"] = new() { S = Status(InvitationStatus.Accepted) } },
                },
            },
            new()
            {
                Update = new Update
                {
                    Key = RecordKey(lookup.InviteId),
                    UpdateExpression = "SET #status = :accepted, #at = :at, #by = :by",
                    ConditionExpression = "#status = :pending AND #expires > :now AND #hash = :hash",
                    ExpressionAttributeNames = new()
                    {
                        ["#status"] = StatusAttribute, ["#expires"] = ExpiresAtMsAttribute, ["#at"] = AcceptedAtAttribute,
                        ["#by"] = AcceptedByAttribute, ["#hash"] = CodeHashAttribute,
                    },
                    ExpressionAttributeValues = new(pending)
                    {
                        [":accepted"] = new() { S = Status(InvitationStatus.Accepted) }, [":at"] = new() { S = Iso(now) },
                        [":by"] = new() { S = userSub }, [":hash"] = new() { S = codeHash },
                    },
                },
            },
        };

        try
        {
            await memberships.AddMemberAsync(userSub, role, lookup.Email, claim, cancellationToken);
        }
        catch (TransactionCanceledException)
        {
            throw new InvitationNotUsableException();
        }
    }

    private Dictionary<string, AttributeValue> Lookup(Invitation invitation, string codeHash, DateTimeOffset expiresAtUtc)
    {
        var item = LookupKey(codeHash);
        item[TenantIdAttribute] = new() { S = TenantId };
        item[InviteIdAttribute] = new() { S = invitation.InviteId };
        item[EmailAttribute] = new() { S = invitation.Email };
        item[RoleAttribute] = new() { S = DynamoMembershipStore.RoleName(invitation.Role) };
        item[StatusAttribute] = new() { S = Status(InvitationStatus.Pending) };
        item[ExpiresAtMsAttribute] = Ms(expiresAtUtc);
        item[DispatchTable.TimeToLiveAttribute] = new() { N = (expiresAtUtc + LookupKeptAfterExpiry).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) };
        return item;
    }

    private static Invitation Record(Dictionary<string, AttributeValue> item) => new(
        item[DispatchTable.SortKey].S[InvitePrefix.Length..],
        item[EmailAttribute].S,
        DynamoMembershipStore.ParseRole(item[RoleAttribute].S),
        ParseStatus(item[StatusAttribute].S),
        DateTimeOffset.Parse(item[SentAtAttribute].S, CultureInfo.InvariantCulture),
        FromMs(item[ExpiresAtMsAttribute]),
        item[CreatedByAttribute].S,
        item.TryGetValue(EmailSentAttribute, out var sent) && sent.BOOL == true,
        item[CodeHashAttribute].S,
        item.TryGetValue(AcceptedAtAttribute, out var at) ? DateTimeOffset.Parse(at.S, CultureInfo.InvariantCulture) : null);

    /// <summary>The current tenant: the business-side keys are built from it, never from a request value.</summary>
    private string TenantId => tenant.TenantId;

    private string TenantPartition => PlatformTable.TenantPrefix + TenantId;

    private Dictionary<string, AttributeValue> RecordKey(string inviteId) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = TenantPartition },
        [DispatchTable.SortKey] = new() { S = InvitePrefix + (IsInviteId(inviteId) ? inviteId : throw new ArgumentException("Not an invitation id.", nameof(inviteId))) },
    };

    private static Dictionary<string, AttributeValue> LookupKey(string codeHash)
    {
        if (codeHash is not { Length: 64 } || !codeHash.All(char.IsAsciiHexDigitLower))
        {
            throw new ArgumentException("Not a code hash.", nameof(codeHash));
        }

        return new()
        {
            [DispatchTable.PartitionKey] = new() { S = PlatformTable.InvitePrefix + codeHash },
            [DispatchTable.SortKey] = new() { S = LookupSortKey },
        };
    }

    private static bool IsInviteId(string? inviteId) => inviteId is { Length: 32 } && inviteId.All(char.IsAsciiHexDigitLower);

    private static string Status(InvitationStatus status) => status.ToString().ToLowerInvariant();

    private static InvitationStatus ParseStatus(string text) => Enum.Parse<InvitationStatus>(text, ignoreCase: true);

    private static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static AttributeValue Ms(DateTimeOffset at) => new() { N = at.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) };

    private static DateTimeOffset FromMs(AttributeValue value) => DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(value.N, CultureInfo.InvariantCulture));
}
