using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>Against DynamoDB Local: two tenants share one table but cannot see each other's items.</summary>
public sealed class TenantScopedTableTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (TenantScopedTable Table, TenantKeys Keys) For(TenantId tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        return (new TenantScopedTable(fixture.Client, Options.Create(fixture.Options), context), new TenantKeys(context));
    }

    [Fact]
    public async Task Each_tenant_reads_its_own_items_and_cannot_reach_the_others()
    {
        var (tableA, keysA) = For(new TenantId(Guid.NewGuid()));
        var (tableB, keysB) = For(new TenantId(Guid.NewGuid()));

        await tableA.PutItemAsync(new PutItemRequest
        {
            Item = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(keysA.Partition),
                [DispatchTable.SortKey] = new AttributeValue("PROFILE"),
                ["BusinessName"] = new AttributeValue("Main Street Plumbing"),
            },
        }, Ct);

        // Tenant A reads its item back.
        var own = await tableA.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new AttributeValue(keysA.Partition) },
        }, Ct);
        Assert.Equal("Main Street Plumbing", Assert.Single(own.Items)["BusinessName"].S);

        // Tenant B's own partition holds nothing.
        var other = await tableB.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new AttributeValue(keysB.Partition) },
        }, Ct);
        Assert.Empty(other.Items ?? []);

        // Tenant B asking for tenant A's key directly is blocked.
        await Assert.ThrowsAsync<DataIsolationException>(() => tableB.GetItemAsync(new GetItemRequest
        {
            Key = new()
            {
                [DispatchTable.PartitionKey] = new AttributeValue(keysA.Partition),
                [DispatchTable.SortKey] = new AttributeValue("PROFILE"),
            },
        }, Ct));
    }
}
