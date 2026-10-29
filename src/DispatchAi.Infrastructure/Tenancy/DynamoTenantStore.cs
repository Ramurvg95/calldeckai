using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Tenancy;

/// <summary>The tenant's own record, <c>T#{tenantId}</c> / <c>TENANT</c>.</summary>
public sealed class DynamoTenantStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : ITenantStore
{
    private const string SortKey = "TENANT";
    private const string ActiveStatus = "active";

    public Task EnsureCurrentTenantAsync(string name, CancellationToken cancellationToken)
    {
        var now = new AttributeValue(time.GetUtcNow().ToString("O"));

        // if_not_exists keeps the original status and creation time when the record already exists.
        return table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(),
            UpdateExpression =
                "SET #name = :name, #status = if_not_exists(#status, :active), CreatedAt = if_not_exists(CreatedAt, :now), UpdatedAt = :now",
            ExpressionAttributeNames = new() { ["#name"] = "Name", ["#status"] = "Status" },
            ExpressionAttributeValues = new()
            {
                [":name"] = new AttributeValue(name),
                [":active"] = new AttributeValue(ActiveStatus),
                [":now"] = now,
            },
        }, cancellationToken);
    }

    public async Task<TenantRecord?> GetCurrentAsync(CancellationToken cancellationToken)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(), ConsistentRead = true }, cancellationToken);

        return response.Item is { Count: > 0 } item
            ? new TenantRecord(item["Name"].S, item["Status"].S)
            : null;
    }

    private Dictionary<string, AttributeValue> Key() => new()
    {
        [DispatchTable.PartitionKey] = new AttributeValue(keys.Partition),
        [DispatchTable.SortKey] = new AttributeValue(SortKey),
    };
}
