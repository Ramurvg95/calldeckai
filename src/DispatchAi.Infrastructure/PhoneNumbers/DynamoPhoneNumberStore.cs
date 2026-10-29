using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.PhoneNumbers;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.PhoneNumbers;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.PhoneNumbers;

/// <summary>
/// Two platform items per number, written together in one transaction:
/// <list type="bullet">
/// <item><c>PHONE#{provider}#{providerNumberId}</c>: which tenant an incoming call is for (AP1).</item>
/// <item><c>E164#{number}</c>: a claim that keeps each E.164 number with at most one tenant (AP2).</item>
/// </list>
/// The conditions on both writes make DynamoDB itself refuse a second tenant, even under concurrent requests.
/// </summary>
public sealed class DynamoPhoneNumberStore(PlatformTable table, ITenantContext tenant) : IPhoneNumberStore
{
    private const string PhoneSortKey = "PHONE";
    private const string E164SortKey = "E164";
    private const string ConditionalCheckFailed = "ConditionalCheckFailed";

    public async Task<PhoneAssignmentOutcome> AssignAsync(PhoneNumberAssignment assignment, CancellationToken cancellationToken)
    {
        var errors = assignment.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.Select(e => e.Message)), nameof(assignment));
        }

        var tenantId = tenant.TenantId.ToString();

        var phonePut = new Put
        {
            Item = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(PhoneKey(assignment.Provider, assignment.ProviderNumberId)),
                [DispatchTable.SortKey] = new AttributeValue(PhoneSortKey),
                ["TenantId"] = new AttributeValue(tenantId),
                ["Provider"] = new AttributeValue(assignment.Provider),
                ["ProviderNumberId"] = new AttributeValue(assignment.ProviderNumberId),
                ["E164"] = new AttributeValue(assignment.E164),
                ["Active"] = new AttributeValue { BOOL = true },
            },
            // New, previously deactivated, or an identical re-assignment to the same tenant.
            ConditionExpression = "attribute_not_exists(PK) OR Active = :inactive OR (TenantId = :tenant AND E164 = :e164)",
            ExpressionAttributeValues = new()
            {
                [":inactive"] = new AttributeValue { BOOL = false },
                [":tenant"] = new AttributeValue(tenantId),
                [":e164"] = new AttributeValue(assignment.E164),
            },
        };

        var e164Put = new Put
        {
            Item = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(E164Key(assignment.E164)),
                [DispatchTable.SortKey] = new AttributeValue(E164SortKey),
                ["TenantId"] = new AttributeValue(tenantId),
                ["Provider"] = new AttributeValue(assignment.Provider),
                ["ProviderNumberId"] = new AttributeValue(assignment.ProviderNumberId),
            },
            // Unclaimed, or already claimed by this tenant for the same provider number.
            ConditionExpression = "attribute_not_exists(PK) OR (TenantId = :tenant AND ProviderNumberId = :providerNumberId)",
            ExpressionAttributeValues = new()
            {
                [":tenant"] = new AttributeValue(tenantId),
                [":providerNumberId"] = new AttributeValue(assignment.ProviderNumberId),
            },
        };

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems = [new TransactWriteItem { Put = phonePut }, new TransactWriteItem { Put = e164Put }],
            }, cancellationToken);
            return PhoneAssignmentOutcome.Assigned;
        }
        catch (TransactionCanceledException ex) when (FailedACondition(ex))
        {
            return PhoneAssignmentOutcome.AlreadyAssignedElsewhere;
        }
    }

    public async Task<bool> DeactivateAsync(string provider, string providerNumberId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId.ToString();
        var current = await GetPhoneItemAsync(provider, providerNumberId, cancellationToken);
        if (current is null || current["TenantId"].S != tenantId || current["Active"].BOOL != true)
        {
            return false;
        }

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems =
                [
                    new TransactWriteItem
                    {
                        Update = new Update
                        {
                            Key = Key(PhoneKey(provider, providerNumberId), PhoneSortKey),
                            UpdateExpression = "SET Active = :inactive",
                            ConditionExpression = "TenantId = :tenant AND Active = :active",
                            ExpressionAttributeValues = new()
                            {
                                [":inactive"] = new AttributeValue { BOOL = false },
                                [":active"] = new AttributeValue { BOOL = true },
                                [":tenant"] = new AttributeValue(tenantId),
                            },
                        },
                    },
                    new TransactWriteItem
                    {
                        // Releasing the claim lets the number be assigned again later.
                        Delete = new Delete
                        {
                            Key = Key(E164Key(current["E164"].S), E164SortKey),
                            ConditionExpression = "TenantId = :tenant",
                            ExpressionAttributeValues = new() { [":tenant"] = new AttributeValue(tenantId) },
                        },
                    },
                ],
            }, cancellationToken);
            return true;
        }
        catch (TransactionCanceledException ex) when (FailedACondition(ex))
        {
            return false;
        }
    }

    public async Task<ActivePhoneNumber?> FindActiveAsync(string provider, string providerNumberId, CancellationToken cancellationToken)
    {
        var item = await GetPhoneItemAsync(provider, providerNumberId, cancellationToken);
        if (item is null || item["Active"].BOOL != true)
        {
            return null;
        }

        return new ActivePhoneNumber(
            new TenantId(Guid.Parse(item["TenantId"].S)),
            item["Provider"].S,
            item["ProviderNumberId"].S,
            item["E164"].S);
    }

    private async Task<Dictionary<string, AttributeValue>?> GetPhoneItemAsync(
        string provider, string providerNumberId, CancellationToken cancellationToken)
    {
        // Ids that could not have been stored cannot be found; never build a key from them.
        if (provider.Contains('#') || providerNumberId.Contains('#'))
        {
            return null;
        }

        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = Key(PhoneKey(provider, providerNumberId), PhoneSortKey),
            ConsistentRead = true,
        }, cancellationToken);

        return response.Item is { Count: > 0 } item ? item : null;
    }

    private static bool FailedACondition(TransactionCanceledException ex) =>
        ex.CancellationReasons?.Any(r => r.Code == ConditionalCheckFailed) ?? false;

    private static string PhoneKey(string provider, string providerNumberId) => $"PHONE#{provider}#{providerNumberId}";

    private static string E164Key(string e164) => $"E164#{e164}";

    private static Dictionary<string, AttributeValue> Key(string partitionKey, string sortKey) => new()
    {
        [DispatchTable.PartitionKey] = new AttributeValue(partitionKey),
        [DispatchTable.SortKey] = new AttributeValue(sortKey),
    };
}
