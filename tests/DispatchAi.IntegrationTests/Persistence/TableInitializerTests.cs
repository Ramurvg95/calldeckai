using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.IntegrationTests.Persistence;

public sealed class TableInitializerTests(DynamoDbTableFixture table) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creates_table_with_keys_index_on_demand_billing_and_ttl()
    {
        var description = (await table.Client.DescribeTableAsync(table.TableName, Ct)).Table;

        Assert.Equal(TableStatus.ACTIVE, description.TableStatus);
        Assert.Contains(description.KeySchema, k => k.AttributeName == DispatchTable.PartitionKey && k.KeyType == KeyType.HASH);
        Assert.Contains(description.KeySchema, k => k.AttributeName == DispatchTable.SortKey && k.KeyType == KeyType.RANGE);

        var gsi1 = Assert.Single(description.GlobalSecondaryIndexes, i => i.IndexName == DispatchTable.Gsi1Name);
        Assert.Contains(gsi1.KeySchema, k => k.AttributeName == DispatchTable.Gsi1PartitionKey && k.KeyType == KeyType.HASH);
        Assert.Contains(gsi1.KeySchema, k => k.AttributeName == DispatchTable.Gsi1SortKey && k.KeyType == KeyType.RANGE);
        Assert.Equal(ProjectionType.ALL, gsi1.Projection.ProjectionType);

        Assert.Equal(BillingMode.PAY_PER_REQUEST, description.BillingModeSummary?.BillingMode ?? BillingMode.PAY_PER_REQUEST);

        var ttl = (await table.Client.DescribeTimeToLiveAsync(
            new DescribeTimeToLiveRequest { TableName = table.TableName }, Ct)).TimeToLiveDescription;
        Assert.Equal(TimeToLiveStatus.ENABLED, ttl.TimeToLiveStatus);
        Assert.Equal(DispatchTable.TimeToLiveAttribute, ttl.AttributeName);
    }

    [Fact]
    public async Task Running_again_is_a_no_op()
    {
        var second = await table.Initializer.EnsureCreatedAsync(Ct);
        var third = await table.Initializer.EnsureCreatedAsync(Ct);

        Assert.False(second.Created);
        Assert.False(third.Created);
        Assert.Equal(TableStatus.ACTIVE, (await table.Client.DescribeTableAsync(table.TableName, Ct)).Table.TableStatus);
    }

    [Fact]
    public async Task Refuses_an_existing_table_with_a_different_schema()
    {
        var wrongName = $"{table.TableName}-wrong";
        await table.Client.CreateTableAsync(new CreateTableRequest
        {
            TableName = wrongName,
            BillingMode = BillingMode.PAY_PER_REQUEST,
            AttributeDefinitions = [new AttributeDefinition("id", ScalarAttributeType.S)],
            KeySchema = [new KeySchemaElement("id", KeyType.HASH)],
        }, Ct);

        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => table.Initializer.EnsureCreatedAsync(wrongName, Ct));
            Assert.Contains("does not have the expected schema", error.Message);
        }
        finally
        {
            await table.Client.DeleteTableAsync(wrongName, Ct);
        }
    }
}
