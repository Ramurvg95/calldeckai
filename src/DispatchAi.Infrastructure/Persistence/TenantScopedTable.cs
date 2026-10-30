using Amazon.DynamoDBv2;
using DispatchAi.Application.Tenancy;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// The only way to read or write tenant-owned items. Every partition key must belong to the current tenant; with no
/// tenant context, every request is rejected.
/// </summary>
public sealed class TenantScopedTable(IAmazonDynamoDB client, ITenantContext tenant, IOptions<DynamoDbOptions> options)
    : GuardedTable(client, options.Value.TableName)
{
    protected override string Scope => $"tenant {tenant.TenantId}";

    protected override bool AllowsGsi1 => true;

    protected override bool IsAllowedPartition(string partitionKey) => TenantKeys.BelongsTo(partitionKey, tenant.TenantId);
}
