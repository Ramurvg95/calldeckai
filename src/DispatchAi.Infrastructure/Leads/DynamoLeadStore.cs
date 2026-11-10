using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Leads;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Leads;

/// <summary>
/// <c>T#{tenant}</c> / <c>LEAD#{id}</c> (the lead, as JSON) and <c>T#{tenant}</c> / <c>CUST#{e164}</c> (the customer).
/// Both are written in one transaction (AP8). Customers live in the tenant's partition, so the same caller is an
/// independent customer of each business they call (AP5).
/// </summary>
public sealed class DynamoLeadStore(TenantScopedTable table, TenantKeys keys) : ILeadStore
{
    public const string LeadPrefix = "LEAD#";
    public const string CustomerPrefix = "CUST#";

    private const string DataAttribute = "Data";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public Task SaveAsync(Lead lead, CancellationToken cancellationToken = default) =>
        WriteAsync(lead, "attribute_not_exists(PK)", cancellationToken);

    public Task ReplaceAsync(Lead lead, CancellationToken cancellationToken = default) =>
        WriteAsync(lead, "attribute_exists(PK)", cancellationToken);

    /// <param name="condition">Create-only or replace-only: neither path can do the other's job.</param>
    private async Task WriteAsync(Lead lead, string condition, CancellationToken cancellationToken)
    {
        var items = new List<TransactWriteItem>
        {
            new()
            {
                Put = new Put
                {
                    Item = new Dictionary<string, AttributeValue>
                    {
                        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                        [DispatchTable.SortKey] = new() { S = LeadPrefix + lead.Id },
                        [DataAttribute] = new() { S = JsonSerializer.Serialize(lead, Json) },
                    },
                    ConditionExpression = condition,
                },
            },
        };

        if (lead.Phone is { } phone)
        {
            var now = lead.CreatedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            var update = new Update
            {
                Key = CustomerKey(phone),
                UpdateExpression = "SET #phone = :phone, #lastSeen = :now, #firstSeen = if_not_exists(#firstSeen, :now)"
                    + (lead.Name is null ? "" : ", #name = :name"),
                ExpressionAttributeNames = new()
                {
                    ["#phone"] = "Phone",
                    ["#lastSeen"] = "LastSeenUtc",
                    ["#firstSeen"] = "FirstSeenUtc",
                },
                ExpressionAttributeValues = new()
                {
                    [":phone"] = new() { S = phone },
                    [":now"] = new() { S = now },
                },
            };

            if (lead.Name is { } name)
            {
                update.ExpressionAttributeNames["#name"] = "Name";
                update.ExpressionAttributeValues[":name"] = new() { S = name };
            }

            items.Add(new TransactWriteItem { Update = update });
        }

        await table.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = items }, cancellationToken);
    }

    public async Task<Lead?> GetAsync(string leadId, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest
        {
            Key = new Dictionary<string, AttributeValue>
            {
                [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
                [DispatchTable.SortKey] = new() { S = LeadPrefix + leadId },
            },
            ConsistentRead = true,
        }, cancellationToken);

        return response.IsItemSet ? JsonSerializer.Deserialize<Lead>(response.Item[DataAttribute].S, Json) : null;
    }

    public async Task<Customer?> GetCustomerAsync(string phone, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = CustomerKey(phone), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet)
        {
            return null;
        }

        var item = response.Item;
        return new Customer(
            item["Phone"].S,
            item.TryGetValue("Name", out var name) ? name.S : null,
            DateTimeOffset.Parse(item["FirstSeenUtc"].S, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(item["LastSeenUtc"].S, CultureInfo.InvariantCulture));
    }

    private Dictionary<string, AttributeValue> CustomerKey(string phone) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
        [DispatchTable.SortKey] = new() { S = CustomerPrefix + phone },
    };
}
