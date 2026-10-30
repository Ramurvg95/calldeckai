using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.IntegrationTests.Persistence;

// Needs no emulator: it checks what happens when there isn't one.
public sealed class DynamoDbLocalTests
{
    [Fact]
    public async Task Unreachable_emulator_fails_fast_with_setup_instructions()
    {
        var serviceUrl = $"http://localhost:{UnusedPort()}";
        var stopwatch = Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<DynamoDbLocalUnavailableException>(
            () => DynamoDbLocal.EnsureReachableAsync(serviceUrl, TestContext.Current.CancellationToken));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Took {stopwatch.Elapsed}.");
        Assert.Contains(serviceUrl, ex.Message);
        Assert.Contains("DynamoDBLocal.jar", ex.Message);
        Assert.Contains("docs/local-development.md", ex.Message);
    }

    private static int UnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
