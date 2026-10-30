using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Telephony;

/// <summary>
/// Two platform items per number, always written together in one transaction:
/// <list type="bullet">
/// <item><c>PHONE#{provider}#{providerNumberId}</c> / <c>PHONE</c>: routing lookup by the id Vapi sends (AP1).</item>
/// <item><c>E164#{e164}</c> / <c>E164</c>: makes the E.164 number unique across tenants (AP2).</item>
/// </list>
/// Each Put is conditional: the item must not exist, be inactive, or already hold the same pairing for the same
/// tenant. So re-running the seed is a no-op, another tenant is refused, and a deactivated number can be reassigned.
/// </summary>
public sealed class DynamoPhoneNumberStore(PlatformTable table, ITenantContext tenant) : IPhoneNumberStore
{
    private const string PhoneSortKey = "PHONE";
    private const string E164SortKey = "E164";

    private const string TenantIdAttribute = "TenantId";
    private const string E164Attribute = "E164";
    private const string ProviderAttribute = "Provider";
    private const string ProviderNumberIdAttribute = "ProviderNumberId";
    private const string PhoneKeyAttribute = "PhoneKey";
    private const string ActiveAttribute = "Active";

    // Attribute names are aliased in expressions because DynamoDB reserves many common words.
    private static readonly Dictionary<string, string> Names = new()
    {
        ["#pk"] = DispatchTable.PartitionKey,
        ["#tenant"] = TenantIdAttribute,
        ["#e164"] = E164Attribute,
        ["#phoneKey"] = PhoneKeyAttribute,
        ["#active"] = ActiveAttribute,
    };

    public async Task AssignAsync(PhoneNumberAssignment assignment, CancellationToken cancellationToken = default)
    {
        var tenantId = tenant.TenantId;
        var phoneKey = PhoneKey(assignment.Provider, assignment.ProviderNumberId);
        var e164Key = E164Key(assignment.E164);

        var values = new Dictionary<string, AttributeValue>
        {
            [":tenant"] = new() { S = tenantId },
            [":e164"] = new() { S = assignment.E164 },
            [":phoneKey"] = new() { S = phoneKey },
            [":inactive"] = new() { BOOL = false },
        };

        try
        {
            await table.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems =
                [
                    new TransactWriteItem
                    {
                        Put = new Put
                        {
                            Item = new Dictionary<string, AttributeValue>
                            {
                                [DispatchTable.PartitionKey] = new() { S = phoneKey },
                                [DispatchTable.SortKey] = new() { S = PhoneSortKey },
                                [TenantIdAttribute] = new() { S = tenantId },
                                [E164Attribute] = new() { S = assignment.E164 },
                                [ProviderAttribute] = new() { S = assignment.Provider },
                                [ProviderNumberIdAttribute] = new() { S = assignment.ProviderNumberId },
                                [ActiveAttribute] = new() { BOOL = true },
                            },
                            ConditionExpression = "attribute_not_exists(#pk) OR #active = :inactive OR (#tenant = :tenant AND #e164 = :e164)",
                            ExpressionAttributeNames = Without(Names, "#phoneKey"),
                            ExpressionAttributeValues = Without(values, ":phoneKey"),
                        },
                    },
                    new TransactWriteItem
                    {
                        Put = new Put
                        {
                            Item = new Dictionary<string, AttributeValue>
                            {
                                [DispatchTable.PartitionKey] = new() { S = e164Key },
                                [DispatchTable.SortKey] = new() { S = E164SortKey },
                                [TenantIdAttribute] = new() { S = tenantId },
                                [PhoneKeyAttribute] = new() { S = phoneKey },
                                [ActiveAttribute] = new() { BOOL = true },
                            },
                            ConditionExpression = "attribute_not_exists(#pk) OR #active = :inactive OR (#tenant = :tenant AND #phoneKey = :phoneKey)",
                            ExpressionAttributeNames = Without(Names, "#e164"),
                            ExpressionAttributeValues = Without(values, ":e164"),
                        },
                    },
                ],
            }, cancellationToken);
        }
        catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(r => r.Code == "ConditionalCheckFailed") == true)
        {
            throw new PhoneNumberConflictException(
                $"{assignment.E164} ({assignment.Provider} {assignment.ProviderNumberId}) is already active for another mapping.");
        }
    }

    public async Task<PhoneMapping?> FindActiveAsync(string provider, string providerNumberId, CancellationToken cancellationToken = default)
    {
        var item = await GetPhoneItemAsync(provider, providerNumberId, cancellationToken);
        if (item is null || !item[ActiveAttribute].BOOL.GetValueOrDefault())
        {
            return null;
        }

        return new PhoneMapping(
            item[TenantIdAttribute].S, item[E164Attribute].S, item[ProviderAttribute].S, item[ProviderNumberIdAttribute].S, Active: true);
    }

    public async Task<bool> DeactivateAsync(string provider, string providerNumberId, CancellationToken cancellationToken = default)
    {
        var tenantId = tenant.TenantId;
        var item = await GetPhoneItemAsync(provider, providerNumberId, cancellationToken);
        if (item is null || item[TenantIdAttribute].S != tenantId)
        {
            return false;
        }

        var phoneKey = PhoneKey(provider, providerNumberId);
        var values = new Dictionary<string, AttributeValue>
        {
            [":tenant"] = new() { S = tenantId },
            [":inactive"] = new() { BOOL = false },
        };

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
                            Key = Key(phoneKey, PhoneSortKey),
                            UpdateExpression = "SET #active = :inactive",
                            ConditionExpression = "#tenant = :tenant",
                            ExpressionAttributeNames = new() { ["#active"] = ActiveAttribute, ["#tenant"] = TenantIdAttribute },
                            ExpressionAttributeValues = values,
                        },
                    },
                    new TransactWriteItem
                    {
                        Update = new Update
                        {
                            Key = Key(E164Key(item[E164Attribute].S), E164SortKey),
                            UpdateExpression = "SET #active = :inactive",
                            ConditionExpression = "#tenant = :tenant AND #phoneKey = :phoneKey",
                            ExpressionAttributeNames = new()
                            {
                                ["#active"] = ActiveAttribute,
                                ["#tenant"] = TenantIdAttribute,
                                ["#phoneKey"] = PhoneKeyAttribute,
                            },
                            ExpressionAttributeValues = new(values) { [":phoneKey"] = new() { S = phoneKey } },
                        },
                    },
                ],
            }, cancellationToken);
        }
        catch (TransactionCanceledException ex) when (ex.CancellationReasons?.Any(r => r.Code == "ConditionalCheckFailed") == true)
        {
            // Reassigned to another tenant between our read and write.
            return false;
        }

        return true;
    }

    private async Task<Dictionary<string, AttributeValue>?> GetPhoneItemAsync(
        string provider, string providerNumberId, CancellationToken cancellationToken)
    {
        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = Key(PhoneKey(provider, providerNumberId), PhoneSortKey),
            ConsistentRead = true,
        }, cancellationToken);

        return response.IsItemSet ? response.Item : null;
    }

    private static string PhoneKey(string provider, string providerNumberId) =>
        $"{PlatformTable.PhonePrefix}{provider}#{providerNumberId}";

    private static string E164Key(string e164) => PlatformTable.E164Prefix + e164;

    private static Dictionary<string, AttributeValue> Key(string pk, string sk) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = pk },
        [DispatchTable.SortKey] = new() { S = sk },
    };

    // DynamoDB rejects expression names or values that the expression does not use.
    private static Dictionary<string, T> Without<T>(Dictionary<string, T> source, string key) =>
        source.Where(p => p.Key != key).ToDictionary();
}
