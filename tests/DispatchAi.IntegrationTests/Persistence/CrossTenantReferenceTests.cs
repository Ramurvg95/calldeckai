using Amazon.DynamoDBv2.Model;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>
/// Tenancy spec, "Cross-tenant references cannot be resolved": a record id that exists only under tenant B resolves
/// as not found when used under tenant A. References are always resolved through the current tenant's own keys,
/// so another tenant's id simply points at nothing. (The booking-level form of this scenario is tested in task 5.3.)
/// </summary>
public sealed class CrossTenantReferenceTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Another_tenants_customer_id_resolves_as_not_found()
    {
        var tenantA = fixture.ForTenant(new TenantId(Guid.NewGuid()));
        var tenantB = fixture.ForTenant(new TenantId(Guid.NewGuid()));
        const string customerSortKey = "CUST#+15555550123";

        // Customer C1 exists only for tenant B.
        await tenantB.Table.PutItemAsync(new PutItemRequest
        {
            Item = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(tenantB.Keys.Partition),
                [DispatchTable.SortKey] = new AttributeValue(customerSortKey),
                ["Name"] = new AttributeValue("Customer of B"),
            },
        }, Ct);

        // Resolving the same customer reference under tenant A finds nothing.
        var underA = await tenantA.Table.GetItemAsync(new GetItemRequest
        {
            Key = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(tenantA.Keys.Partition),
                [DispatchTable.SortKey] = new AttributeValue(customerSortKey),
            },
            ConsistentRead = true,
        }, Ct);
        Assert.True(underA.Item is null || underA.Item.Count == 0);

        // Tenant B still has its customer.
        var underB = await tenantB.Table.GetItemAsync(new GetItemRequest
        {
            Key = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(tenantB.Keys.Partition),
                [DispatchTable.SortKey] = new AttributeValue(customerSortKey),
            },
            ConsistentRead = true,
        }, Ct);
        Assert.Equal("Customer of B", underB.Item["Name"].S);
    }

    [Fact]
    public async Task Writing_a_record_that_links_to_another_tenants_partition_is_blocked()
    {
        var tenantA = fixture.ForTenant(new TenantId(Guid.NewGuid()));
        var tenantB = fixture.ForTenant(new TenantId(Guid.NewGuid()));

        // An appointment for tenant A must never be stored in, or indexed under, tenant B's partition.
        await Assert.ThrowsAsync<DataIsolationException>(() => tenantA.Table.PutItemAsync(new PutItemRequest
        {
            Item = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(tenantB.Keys.Partition),
                [DispatchTable.SortKey] = new AttributeValue("APPT#1"),
            },
        }, Ct));
    }
}
