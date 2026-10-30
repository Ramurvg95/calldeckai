using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Persistence;

public sealed class TenantScopedTableTests
{
    private const string Table = "dispatch-test";

    private readonly RecordingDynamoDbClient _recorder;
    private readonly TenantContext _tenant = new();
    private readonly TenantScopedTable _table;

    public TenantScopedTableTests()
    {
        (var client, _recorder) = RecordingDynamoDbClient.Create();
        _table = new TenantScopedTable(client, _tenant, Options.Create(new DynamoDbOptions { TableName = Table }));
    }

    private static Dictionary<string, AttributeValue> Key(string pk, string sk = "PROFILE") => new()
    {
        [DispatchTable.PartitionKey] = new() { S = pk },
        [DispatchTable.SortKey] = new() { S = sk },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- own tenant: allowed and forwarded ---

    [Fact]
    public async Task Own_tenant_key_is_sent_with_the_application_table_name()
    {
        _tenant.Set("tenant-a");

        await _table.GetItemAsync(new GetItemRequest { Key = Key("T#tenant-a") }, Ct);

        var (method, request) = Assert.Single(_recorder.Calls);
        Assert.Equal("GetItemAsync", method);
        Assert.Equal(Table, ((GetItemRequest)request!).TableName);
    }

    [Fact]
    public async Task Own_tenant_sub_partition_is_allowed()
    {
        _tenant.Set("tenant-a");

        await _table.PutItemAsync(new PutItemRequest { Item = Key("T#tenant-a#RES#r1", "UNIT#2026-11-02T14:00Z") }, Ct);

        Assert.Single(_recorder.Calls);
    }

    [Fact]
    public async Task Own_tenant_query_on_gsi1_is_allowed()
    {
        _tenant.Set("tenant-a");

        await _table.QueryAsync(new QueryRequest
        {
            IndexName = DispatchTable.Gsi1Name,
            KeyConditionExpression = "GSI1PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new() { S = "T#tenant-a#CONV" } },
        }, Ct);

        Assert.Single(_recorder.Calls);
    }

    // --- foreign prefix: rejected before sending ---

    [Fact]
    public async Task Foreign_tenant_get_is_rejected_before_any_request_is_sent()
    {
        _tenant.Set("tenant-a");

        var ex = await Assert.ThrowsAsync<TenantIsolationException>(
            () => _table.GetItemAsync(new GetItemRequest { Key = Key("T#tenant-b") }, Ct));

        Assert.Contains("T#tenant-b", ex.Message);
        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Tenant_id_that_extends_own_id_is_rejected()
    {
        _tenant.Set("abc");

        await Assert.ThrowsAsync<TenantIsolationException>(
            () => _table.GetItemAsync(new GetItemRequest { Key = Key("T#abcd") }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Platform_key_is_rejected()
    {
        _tenant.Set("tenant-a");

        await Assert.ThrowsAsync<TenantIsolationException>(
            () => _table.GetItemAsync(new GetItemRequest { Key = Key("PHONE#vapi#123", "PHONE") }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Foreign_gsi1_partition_in_put_is_rejected()
    {
        _tenant.Set("tenant-a");
        var item = Key("T#tenant-a", "CONV#c1");
        item[DispatchTable.Gsi1PartitionKey] = new() { S = "T#tenant-b#CONV" };

        await Assert.ThrowsAsync<TenantIsolationException>(() => _table.PutItemAsync(new PutItemRequest { Item = item }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Foreign_query_partition_is_rejected()
    {
        _tenant.Set("tenant-a");

        await Assert.ThrowsAsync<TenantIsolationException>(() => _table.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :sk)",
            ExpressionAttributeValues = new()
            {
                [":pk"] = new() { S = "T#tenant-b" },
                [":sk"] = new() { S = "LEAD#" },
            },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Theory]
    [InlineData("SK = :sk AND PK = :pk")] // partition not first: the guard cannot be sure which value is the partition
    [InlineData("#p = :pk")]               // aliased attribute name
    [InlineData("PK = :pk2")]              // a different placeholder
    public async Task Query_that_does_not_follow_the_key_convention_is_rejected(string keyCondition)
    {
        _tenant.Set("tenant-a");

        await Assert.ThrowsAsync<TenantIsolationException>(() => _table.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = keyCondition,
            ExpressionAttributeNames = new() { ["#p"] = "PK" },
            ExpressionAttributeValues = new()
            {
                [":pk"] = new() { S = "T#tenant-a" },
                [":pk2"] = new() { S = "T#tenant-a" },
                [":sk"] = new() { S = "PROFILE" },
            },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Transaction_with_one_foreign_item_is_rejected_whole()
    {
        _tenant.Set("tenant-a");

        await Assert.ThrowsAsync<TenantIsolationException>(() => _table.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new TransactWriteItem { Put = new Put { Item = Key("T#tenant-a", "APPT#a1") } },
                new TransactWriteItem { Put = new Put { Item = Key("T#tenant-b#RES#r1", "UNIT#2026-11-02T14:00Z") } },
            ],
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Update_that_sets_gsi1_partition_is_rejected()
    {
        _tenant.Set("tenant-a");

        await Assert.ThrowsAsync<TenantIsolationException>(() => _table.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key("T#tenant-a", "CONV#c1"),
            UpdateExpression = "SET #g = :g",
            ExpressionAttributeNames = new() { ["#g"] = DispatchTable.Gsi1PartitionKey },
            ExpressionAttributeValues = new() { [":g"] = new() { S = "T#tenant-b#CONV" } },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Request_naming_another_table_is_rejected()
    {
        _tenant.Set("tenant-a");

        await Assert.ThrowsAsync<TenantIsolationException>(
            () => _table.GetItemAsync(new GetItemRequest { TableName = "other-table", Key = Key("T#tenant-a") }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    // --- no tenant context ---

    [Fact]
    public async Task Access_without_tenant_context_is_rejected_before_any_request_is_sent()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _table.PutItemAsync(new PutItemRequest { Item = Key("T#tenant-a", "LEAD#l1") }, Ct));

        Assert.Empty(_recorder.Calls);
    }
}
