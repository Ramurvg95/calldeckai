using Amazon.DynamoDBv2.Model;
using DispatchAi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>Offline: the platform table accepts only platform items and can never reach tenant-owned data.</summary>
public sealed class PlatformTableGuardTests
{
    private readonly RecordingDynamoDb _recorder;
    private readonly PlatformTable _table;

    public PlatformTableGuardTests()
    {
        (var client, _recorder) = RecordingDynamoDb.Create();
        _table = new PlatformTable(client, Options.Create(new DynamoDbOptions { TableName = "dispatch-guard-tests" }));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static GetItemRequest Get(string pk) => new()
    {
        Key = new() { [DispatchTable.PartitionKey] = new AttributeValue(pk), [DispatchTable.SortKey] = new AttributeValue("X") },
    };

    [Theory]
    [InlineData("PHONE#vapi#pn_123")]
    [InlineData("E164#+15555550100")]
    [InlineData("USER#auth0|abc")]
    [InlineData("CALL#call_1")]
    public async Task Platform_items_are_allowed(string partitionKey)
    {
        await _table.GetItemAsync(Get(partitionKey), Ct);

        Assert.Single(_recorder.Calls);
    }

    [Theory]
    [InlineData("T#0a6c1d2e00004000800000000000000a")]
    [InlineData("T#0a6c1d2e00004000800000000000000a#RES#crew1")]
    [InlineData("SOMETHING#else")]
    public async Task Tenant_and_unknown_items_are_blocked_before_anything_is_sent(string partitionKey)
    {
        await Assert.ThrowsAsync<DataIsolationException>(() => _table.GetItemAsync(Get(partitionKey), Ct));

        Assert.Empty(_recorder.Calls);
    }
}
