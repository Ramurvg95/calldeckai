using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.IntegrationTests.Persistence;

public sealed class DispatchTableTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creates_table_with_keys_gsi1_on_demand_billing_and_ttl()
    {
        var table = (await fixture.Client.DescribeTableAsync(fixture.TableName, Ct)).Table;

        AssertKeys(table.KeySchema, DispatchTable.PartitionKey, DispatchTable.SortKey);
        var gsi1 = Assert.Single(table.GlobalSecondaryIndexes);
        Assert.Equal(DispatchTable.Gsi1Name, gsi1.IndexName);
        AssertKeys(gsi1.KeySchema, DispatchTable.Gsi1PartitionKey, DispatchTable.Gsi1SortKey);
        Assert.Equal(ProjectionType.ALL, gsi1.Projection.ProjectionType);
        Assert.Equal(BillingMode.PAY_PER_REQUEST, table.BillingModeSummary?.BillingMode);

        var ttl = (await fixture.Client.DescribeTimeToLiveAsync(
            new DescribeTimeToLiveRequest { TableName = fixture.TableName }, Ct)).TimeToLiveDescription;
        Assert.Equal(TimeToLiveStatus.ENABLED, ttl.TimeToLiveStatus);
        Assert.Equal(DispatchTable.TimeToLiveAttribute, ttl.AttributeName);
    }

    [Fact]
    public async Task Running_again_on_an_existing_table_is_a_no_op_and_keeps_items()
    {
        await fixture.Client.PutItemAsync(fixture.TableName, new Dictionary<string, AttributeValue>
        {
            [DispatchTable.PartitionKey] = new() { S = "T#idempotency-check" },
            [DispatchTable.SortKey] = new() { S = "PROFILE" },
        }, Ct);

        await DispatchTable.EnsureCreatedAsync(fixture.Client, fixture.TableName, Ct);
        await DispatchTable.EnsureCreatedAsync(fixture.Client, fixture.TableName, Ct);

        var item = await fixture.Client.GetItemAsync(fixture.TableName, new Dictionary<string, AttributeValue>
        {
            [DispatchTable.PartitionKey] = new() { S = "T#idempotency-check" },
            [DispatchTable.SortKey] = new() { S = "PROFILE" },
        }, Ct);
        Assert.True(item.IsItemSet);
    }

    [Fact]
    public async Task Concurrent_runs_on_a_new_table_both_succeed()
    {
        var tableName = $"test-{Guid.NewGuid():N}";
        try
        {
            await Task.WhenAll(
                DispatchTable.EnsureCreatedAsync(fixture.Client, tableName, Ct),
                DispatchTable.EnsureCreatedAsync(fixture.Client, tableName, Ct));

            var table = (await fixture.Client.DescribeTableAsync(tableName, Ct)).Table;
            Assert.Equal(TableStatus.ACTIVE, table.TableStatus);
        }
        finally
        {
            await fixture.Client.DeleteTableAsync(tableName, Ct);
        }
    }

    [Fact]
    public async Task Existing_table_with_a_different_schema_is_rejected()
    {
        var tableName = $"test-{Guid.NewGuid():N}";
        await fixture.Client.CreateTableAsync(new CreateTableRequest
        {
            TableName = tableName,
            BillingMode = BillingMode.PAY_PER_REQUEST,
            AttributeDefinitions = [new AttributeDefinition("id", ScalarAttributeType.S)],
            KeySchema = [new KeySchemaElement("id", KeyType.HASH)],
        }, Ct);
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => DispatchTable.EnsureCreatedAsync(fixture.Client, tableName, Ct));

            Assert.Contains(tableName, ex.Message);
        }
        finally
        {
            await fixture.Client.DeleteTableAsync(tableName, Ct);
        }
    }

    private static void AssertKeys(List<KeySchemaElement> keySchema, string hashKey, string rangeKey)
    {
        Assert.Equal(2, keySchema.Count);
        Assert.Contains(keySchema, k => k.AttributeName == hashKey && k.KeyType == KeyType.HASH);
        Assert.Contains(keySchema, k => k.AttributeName == rangeKey && k.KeyType == KeyType.RANGE);
    }
}
