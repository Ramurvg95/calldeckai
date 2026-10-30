using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>The guard against a real DynamoDB engine: rejected requests leave nothing in the table.</summary>
public sealed class TenantScopedTableIntegrationTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TenantScopedTable TableFor(TenantContext context) =>
        new(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));

    private static TenantContext ContextFor(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        return context;
    }

    private static Dictionary<string, AttributeValue> Key(string pk, string sk) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = pk },
        [DispatchTable.SortKey] = new() { S = sk },
    };

    private async Task<bool> ExistsAsync(string pk, string sk) =>
        (await fixture.Client.GetItemAsync(fixture.TableName, Key(pk, sk), Ct)).IsItemSet;

    [Fact]
    public async Task Own_tenant_writes_and_reads_through_the_guard()
    {
        var context = ContextFor("tenant-own");
        var keys = new TenantKeys(context);
        var table = TableFor(context);

        await table.PutItemAsync(new PutItemRequest { Item = Key(keys.Tenant, "LEAD#l1") }, Ct);
        var read = await table.GetItemAsync(new GetItemRequest { Key = Key(keys.Tenant, "LEAD#l1") }, Ct);

        Assert.True(read.IsItemSet);
    }

    [Fact]
    public async Task Foreign_prefix_write_is_rejected_and_nothing_is_stored()
    {
        var table = TableFor(ContextFor("tenant-a"));

        await Assert.ThrowsAsync<TenantIsolationException>(
            () => table.PutItemAsync(new PutItemRequest { Item = Key("T#tenant-b", "LEAD#l1") }, Ct));

        Assert.False(await ExistsAsync("T#tenant-b", "LEAD#l1"));
    }

    [Fact]
    public async Task Foreign_tenant_item_cannot_be_read()
    {
        await fixture.Client.PutItemAsync(fixture.TableName, Key("T#tenant-other", "CUST#+15550001111"), Ct);
        var table = TableFor(ContextFor("tenant-a"));

        await Assert.ThrowsAsync<TenantIsolationException>(
            () => table.GetItemAsync(new GetItemRequest { Key = Key("T#tenant-other", "CUST#+15550001111") }, Ct));
    }

    [Fact]
    public async Task Write_without_tenant_context_is_refused_and_nothing_is_stored()
    {
        var table = TableFor(new TenantContext());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => table.PutItemAsync(new PutItemRequest { Item = Key("T#tenant-a", "LEAD#no-context") }, Ct));

        Assert.False(await ExistsAsync("T#tenant-a", "LEAD#no-context"));
    }

    [Fact]
    public async Task Transaction_with_a_foreign_item_stores_none_of_its_items()
    {
        var table = TableFor(ContextFor("tenant-a"));

        await Assert.ThrowsAsync<TenantIsolationException>(() => table.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new TransactWriteItem { Put = new Put { Item = Key("T#tenant-a", "APPT#tx1") } },
                new TransactWriteItem { Put = new Put { Item = Key("T#tenant-b#RES#r1", "UNIT#2026-11-02T14:00Z") } },
            ],
        }, Ct));

        Assert.False(await ExistsAsync("T#tenant-a", "APPT#tx1"));
        Assert.False(await ExistsAsync("T#tenant-b#RES#r1", "UNIT#2026-11-02T14:00Z"));
    }

    [Fact]
    public async Task Query_returns_only_own_partition()
    {
        await fixture.Client.PutItemAsync(fixture.TableName, Key("T#tenant-q", "LEAD#1"), Ct);
        await fixture.Client.PutItemAsync(fixture.TableName, Key("T#tenant-q2", "LEAD#1"), Ct);
        var table = TableFor(ContextFor("tenant-q"));

        var result = await table.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :sk)",
            ExpressionAttributeValues = new()
            {
                [":pk"] = new() { S = "T#tenant-q" },
                [":sk"] = new() { S = "LEAD#" },
            },
        }, Ct);

        var item = Assert.Single(result.Items);
        Assert.Equal("T#tenant-q", item[DispatchTable.PartitionKey].S);
    }
}
