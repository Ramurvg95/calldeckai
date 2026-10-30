using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>
/// Class fixture: each test class that uses it gets its own freshly created table on DynamoDB Local, deleted
/// afterwards, so test classes can run in parallel without seeing each other's items.
/// </summary>
/// <remarks>
/// Endpoint: <c>DYNAMODB_LOCAL_URL</c>, default <c>http://localhost:8000</c>. If the emulator is not running, every
/// test in the class fails within seconds with instructions for starting it.
/// </remarks>
public sealed class DynamoDbTableFixture : IAsyncLifetime
{
    public string ServiceUrl { get; } = Environment.GetEnvironmentVariable("DYNAMODB_LOCAL_URL") is { Length: > 0 } url
        ? url
        : "http://localhost:8000";

    public string TableName { get; } = $"test-{Guid.NewGuid():N}";

    public IAmazonDynamoDB Client { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await DynamoDbLocal.EnsureReachableAsync(ServiceUrl, cancellationToken);

        Client = DynamoDbClientFactory.Create(new DynamoDbOptions { ServiceUrl = ServiceUrl, TableName = TableName });
        await DispatchTable.EnsureCreatedAsync(Client, TableName, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (Client is null)
        {
            return;
        }

        try
        {
            await Client.DeleteTableAsync(TableName);
        }
        catch (ResourceNotFoundException)
        {
        }

        Client.Dispose();
    }
}
