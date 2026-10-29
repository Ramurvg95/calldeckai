using Amazon.DynamoDBv2;
using DispatchAi.Application.Tenancy;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// Table access for tenant-owned data. Every partition key in a request must be the current tenant's
/// (<c>T#{tenantId}</c> or <c>T#{tenantId}#...</c>); anything else, including any request made before a tenant is
/// set, is blocked before it reaches DynamoDB (design D6, layer 3).
/// </summary>
public sealed class TenantScopedTable(
    IAmazonDynamoDB dynamoDb,
    IOptions<DynamoDbOptions> options,
    ITenantContext tenant) : GuardedTable(dynamoDb, options)
{
    protected override void EnsureAllowed(string partitionKey)
    {
        // Reading TenantId throws when no tenant is set, so unbound requests are refused here too.
        var current = tenant.TenantId;

        if (!TenantKeys.BelongsTo(partitionKey, current))
        {
            throw new DataIsolationException(
                $"Blocked a request for partition '{partitionKey}': it does not belong to the current tenant.");
        }
    }
}
