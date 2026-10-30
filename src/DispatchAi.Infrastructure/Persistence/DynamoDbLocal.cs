using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>Thrown when DynamoDB Local is not answering; the message says how to start it.</summary>
public sealed class DynamoDbLocalUnavailableException(string message, Exception innerException)
    : InvalidOperationException(message, innerException);

public static class DynamoDbLocal
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// One quick request with no retries, so a missing emulator fails in seconds with setup instructions instead of
    /// after the SDK's retry back-off with a bare connection error.
    /// </summary>
    public static async Task EnsureReachableAsync(string serviceUrl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceUrl);

        var config = new AmazonDynamoDBConfig { ServiceURL = serviceUrl, MaxErrorRetry = 0, Timeout = ProbeTimeout };
        using var client = new AmazonDynamoDBClient(new BasicAWSCredentials("local", "local"), config);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            await client.ListTablesAsync(new ListTablesRequest { Limit = 1 }, timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DynamoDbLocalUnavailableException(NotReachableMessage(serviceUrl, ex), ex);
        }
    }

    private static string NotReachableMessage(string serviceUrl, Exception ex) => $"""
        DynamoDB Local is not reachable at {serviceUrl} ({Reason(ex)}).
        Start it in a separate terminal, then run again:
          Java (from the folder you extracted it to):
            java -Djava.library.path=./DynamoDBLocal_lib -jar DynamoDBLocal.jar -inMemory -port 8000 -disableTelemetry
          Docker:
            docker run --rm -p 8000:8000 amazon/dynamodb-local:latest -jar DynamoDBLocal.jar -inMemory -disableTelemetry
        Full setup instructions: docs/local-development.md, section 4.
        """;

    private static string Reason(Exception ex) => ex is OperationCanceledException
        ? $"no response within {ProbeTimeout.TotalSeconds:0} s"
        : $"{ex.GetType().Name}: {ex.Message}";
}
