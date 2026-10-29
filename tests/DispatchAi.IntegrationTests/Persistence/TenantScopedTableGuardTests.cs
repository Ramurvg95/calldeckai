using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>
/// Offline: the guard must block other tenants' keys, and requests without a tenant, before the DynamoDB client is
/// called. A recording client proves that nothing was sent.
/// </summary>
public sealed class TenantScopedTableGuardTests
{
    private const string Table = "dispatch-guard-tests";
    private static readonly TenantId s_tenantA = new(Guid.Parse("0a6c1d2e-0000-4000-8000-00000000000a"));
    private static readonly TenantId s_tenantB = new(Guid.Parse("0b6c1d2e-0000-4000-8000-00000000000b"));
    private static readonly string s_partitionA = $"T#{s_tenantA}";
    private static readonly string s_partitionB = $"T#{s_tenantB}";

    private readonly RecordingDynamoDb _recorder;
    private readonly TenantScopedTable _tableForA;
    private readonly TenantContext _contextA = new();

    public TenantScopedTableGuardTests()
    {
        _contextA.Set(s_tenantA);
        (var client, _recorder) = RecordingDynamoDb.Create();
        _tableForA = new TenantScopedTable(client, Options.Create(new DynamoDbOptions { TableName = Table }), _contextA);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, AttributeValue> Key(string pk, string sk = "PROFILE") =>
        new() { [DispatchTable.PartitionKey] = new AttributeValue(pk), [DispatchTable.SortKey] = new AttributeValue(sk) };

    [Fact]
    public async Task Own_partition_is_allowed_and_the_table_name_is_filled_in()
    {
        await _tableForA.GetItemAsync(new GetItemRequest { Key = Key(s_partitionA) }, Ct);
        await _tableForA.GetItemAsync(new GetItemRequest { Key = Key($"{s_partitionA}#RES#crew1", "UNIT#x") }, Ct);

        Assert.Equal(2, _recorder.Calls.Count);
        Assert.All(_recorder.Calls, c => Assert.Equal(Table, ((GetItemRequest)c.Request!).TableName));
    }

    [Fact]
    public async Task Another_tenants_key_is_blocked_for_every_operation_before_anything_is_sent()
    {
        var foreign = Key(s_partitionB);

        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.GetItemAsync(new GetItemRequest { Key = foreign }, Ct));
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.PutItemAsync(new PutItemRequest { Item = foreign }, Ct));
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.DeleteItemAsync(new DeleteItemRequest { Key = foreign }, Ct));
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.UpdateItemAsync(
            new UpdateItemRequest { Key = foreign, UpdateExpression = "SET Name = :n" }, Ct));
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new AttributeValue(s_partitionB) },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task A_lookalike_prefix_is_not_treated_as_the_tenants_own()
    {
        // "T#{tenantA}x..." starts with "T#{tenantA}" but is not tenant A's partition.
        await Assert.ThrowsAsync<DataIsolationException>(() =>
            _tableForA.GetItemAsync(new GetItemRequest { Key = Key($"{s_partitionA}x") }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Requests_without_a_tenant_are_refused_before_anything_is_sent()
    {
        var (client, recorder) = RecordingDynamoDb.Create();
        var unbound = new TenantScopedTable(client, Options.Create(new DynamoDbOptions { TableName = Table }), new TenantContext());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unbound.GetItemAsync(new GetItemRequest { Key = Key(s_partitionA) }, Ct));

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task A_transaction_with_one_foreign_item_is_blocked_entirely()
    {
        var request = new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new TransactWriteItem { Put = new Put { Item = Key(s_partitionA, "APPT#1") } },
                new TransactWriteItem { Put = new Put { Item = Key(s_partitionB, "APPT#2") } },
            ],
        };

        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.TransactWriteItemsAsync(request, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task An_item_cannot_be_indexed_under_another_tenants_partition()
    {
        var item = Key(s_partitionA, "CONV#1");
        item[DispatchTable.Gsi1PartitionKey] = new AttributeValue($"{s_partitionB}#CONV");

        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.PutItemAsync(new PutItemRequest { Item = item }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Updates_may_not_change_the_index_partition()
    {
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.UpdateItemAsync(new UpdateItemRequest
        {
            Key = Key(s_partitionA, "CONV#1"),
            UpdateExpression = "SET #g = :g",
            ExpressionAttributeNames = new() { ["#g"] = DispatchTable.Gsi1PartitionKey },
            ExpressionAttributeValues = new() { [":g"] = new AttributeValue($"{s_partitionB}#CONV") },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Queries_must_name_their_partition_so_it_can_be_checked()
    {
        // A partition placeholder other than :pk could hide a foreign value from the guard.
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :other",
            ExpressionAttributeValues = new() { [":other"] = new AttributeValue(s_partitionB) },
        }, Ct));

        // A GSI1PK condition without the index (or the reverse) is refused.
        await Assert.ThrowsAsync<DataIsolationException>(() => _tableForA.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "GSI1PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new AttributeValue($"{s_partitionA}#CONV") },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Requests_may_not_target_another_table()
    {
        await Assert.ThrowsAsync<DataIsolationException>(() =>
            _tableForA.GetItemAsync(new GetItemRequest { TableName = "some-other-table", Key = Key(s_partitionA) }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public void Tenant_keys_are_always_built_from_the_context()
    {
        var keys = new TenantKeys(_contextA);

        Assert.Equal(s_partitionA, keys.Partition);
        Assert.Equal($"{s_partitionA}#RES#crew1", keys.SubPartition("RES", "crew1"));
        Assert.Equal($"{s_partitionA}#CONV", keys.IndexPartition("CONV"));
        Assert.Throws<ArgumentException>(() => keys.SubPartition("RES", "a#b"));
        Assert.Throws<InvalidOperationException>(() => new TenantKeys(new TenantContext()).Partition);
    }
}
