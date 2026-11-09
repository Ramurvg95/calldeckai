using Amazon.DynamoDBv2.Model;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Persistence;

public sealed class PlatformTableTests
{
    private readonly RecordingDynamoDbClient _recorder;
    private readonly PlatformTable _table;

    public PlatformTableTests()
    {
        (var client, _recorder) = RecordingDynamoDbClient.Create();
        _table = new PlatformTable(client, Options.Create(new DynamoDbOptions { TableName = "dispatch-test" }));
    }

    private static Dictionary<string, AttributeValue> Key(string pk, string sk) => new()
    {
        [DispatchTable.PartitionKey] = new() { S = pk },
        [DispatchTable.SortKey] = new() { S = sk },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PHONE#vapi#pn_123", "PHONE")]
    [InlineData("E164#+15551234567", "E164")]
    [InlineData("USER#sub-1", "MEMBER#tenant-a")]
    [InlineData("CALL#call-1", "CALL")]
    [InlineData("OAUTH#state-1", "OAUTH")]
    [InlineData("OPTOUT#+15555550123", "OPTOUT")]
    public async Task Platform_keys_are_allowed(string pk, string sk)
    {
        await _table.GetItemAsync(new GetItemRequest { Key = Key(pk, sk) }, Ct);

        Assert.Single(_recorder.Calls);
    }

    [Theory]
    [InlineData("T#tenant-a")]
    [InlineData("PHONE#")] // a bare prefix names no item
    [InlineData("OAUTH#")]
    [InlineData("OPTOUT#")]
    [InlineData("SOMETHING#else")]
    public async Task Other_keys_are_rejected_before_any_request_is_sent(string pk)
    {
        await Assert.ThrowsAsync<TenantIsolationException>(
            () => _table.PutItemAsync(new PutItemRequest { Item = Key(pk, "X") }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Gsi1_query_is_rejected()
    {
        await Assert.ThrowsAsync<TenantIsolationException>(() => _table.QueryAsync(new QueryRequest
        {
            IndexName = DispatchTable.Gsi1Name,
            KeyConditionExpression = "GSI1PK = :pk",
            ExpressionAttributeValues = new() { [":pk"] = new() { S = "USER#sub-1" } },
        }, Ct));

        Assert.Empty(_recorder.Calls);
    }

    [Fact]
    public async Task Membership_query_is_allowed()
    {
        await _table.QueryAsync(new QueryRequest
        {
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :sk)",
            ExpressionAttributeValues = new()
            {
                [":pk"] = new() { S = "USER#sub-1" },
                [":sk"] = new() { S = "MEMBER#" },
            },
        }, Ct);

        Assert.Single(_recorder.Calls);
    }
}
