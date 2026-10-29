using System.Net.Sockets;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>Where integration tests find DynamoDB Local, and the fail-fast check that it is running.</summary>
public static class DynamoDbLocal
{
    /// <summary>Overrides the default endpoint, for example when DynamoDB Local runs on another port.</summary>
    public const string EndpointVariable = "DISPATCH_DYNAMODB_URL";
    public const string DefaultEndpoint = "http://localhost:8000";

    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(2);

    public static string Endpoint =>
        Environment.GetEnvironmentVariable(EndpointVariable) is { Length: > 0 } url ? url : DefaultEndpoint;

    /// <summary>
    /// Throws <see cref="DynamoDbLocalUnavailableException"/> with setup instructions if nothing accepts
    /// connections at <paramref name="endpoint"/> within two seconds. This avoids slow SDK retries and
    /// unhelpful socket errors in every test.
    /// </summary>
    public static async Task EnsureReachableAsync(string endpoint, CancellationToken cancellationToken)
    {
        var uri = new Uri(endpoint);
        using var tcp = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(s_connectTimeout);

        try
        {
            await tcp.ConnectAsync(uri.Host, uri.Port, timeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new DynamoDbLocalUnavailableException(endpoint, ex);
        }
    }
}

public sealed class DynamoDbLocalUnavailableException(string endpoint, Exception inner) : Exception(
    $"""
    DynamoDB Local is not reachable at {endpoint}. Integration tests need it running.
    Start it in a separate terminal:
      cd ~/tools/dynamodb-local && java -Djava.library.path=./DynamoDBLocal_lib -jar DynamoDBLocal.jar -inMemory -sharedDb -port 8000 -disableTelemetry
    First-time setup: docs/local-development.md, section 4.
    To use a different endpoint, set {DynamoDbLocal.EndpointVariable}.
    """,
    inner);
