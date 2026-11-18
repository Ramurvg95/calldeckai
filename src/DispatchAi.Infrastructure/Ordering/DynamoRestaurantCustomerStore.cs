using System.Globalization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Ordering;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Ordering;

/// <summary>
/// <c>T#{tenant}</c> / <c>CUSTOMER#{e164}</c> (call-quality): the name of the caller's last order and when it was
/// placed, removed by TTL a year after the last order.
/// </summary>
public sealed class DynamoRestaurantCustomerStore(TenantScopedTable table, TenantKeys keys) : IRestaurantCustomerStore
{
    private const string SortKeyPrefix = "CUSTOMER#";
    private const string NameAttribute = "Name";
    private const string LastOrderAttribute = "LastOrderAtUtc";
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(365);

    public async Task<RestaurantCustomer?> GetAsync(string phoneE164, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phoneE164);
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(phoneE164) }, cancellationToken);
        return response.IsItemSet && response.Item.TryGetValue(NameAttribute, out var name)
            ? new RestaurantCustomer(name.S, DateTimeOffset.Parse(response.Item[LastOrderAttribute].S, CultureInfo.InvariantCulture))
            : null;
    }

    public async Task RememberAsync(string phoneE164, string name, DateTimeOffset orderedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phoneE164);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var item = Key(phoneE164);
        item[NameAttribute] = new() { S = name };
        item[LastOrderAttribute] = new() { S = orderedAtUtc.ToString("O", CultureInfo.InvariantCulture) };
        item[DispatchTable.TimeToLiveAttribute] = new() { N = (orderedAtUtc + KeptFor).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) };
        await table.PutItemAsync(new PutItemRequest { Item = item }, cancellationToken);
    }

    private Dictionary<string, AttributeValue> Key(string phoneE164) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = SortKeyPrefix + phoneE164 },
    };
}
