using System.Net;
using System.Net.Sockets;

namespace DispatchAi.IntegrationTests.Persistence;

// No fixture here: this class tests what happens when the emulator is NOT available.
public sealed class DynamoDbLocalTests
{
    [Fact]
    public async Task Unreachable_endpoint_fails_fast_with_setup_instructions()
    {
        var endpoint = $"http://127.0.0.1:{FindClosedPort()}";

        var error = await Assert.ThrowsAsync<DynamoDbLocalUnavailableException>(
            () => DynamoDbLocal.EnsureReachableAsync(endpoint, TestContext.Current.CancellationToken));

        Assert.Contains($"DynamoDB Local is not reachable at {endpoint}", error.Message);
        Assert.Contains("DynamoDBLocal.jar", error.Message);
        Assert.Contains("docs/local-development.md", error.Message);
        Assert.Contains(DynamoDbLocal.EndpointVariable, error.Message);
    }

    // Binds an ephemeral port and releases it, so nothing is listening there afterwards.
    private static int FindClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
