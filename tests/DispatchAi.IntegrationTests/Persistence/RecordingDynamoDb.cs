using System.Reflection;
using Amazon.DynamoDBv2;

namespace DispatchAi.IntegrationTests.Persistence;

/// <summary>
/// Stand-in for the DynamoDB client that records every call and answers with an empty response.
/// Guard tests use it to prove that a blocked request never reached the client at all.
/// </summary>
public class RecordingDynamoDb : DispatchProxy
{
    public List<(string Method, object? Request)> Calls { get; } = [];

    public static (IAmazonDynamoDB Client, RecordingDynamoDb Recorder) Create()
    {
        var client = Create<IAmazonDynamoDB, RecordingDynamoDb>();
        return (client, (RecordingDynamoDb)(object)client);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        Calls.Add((targetMethod.Name, args is { Length: > 0 } ? args[0] : null));

        // Async SDK methods return Task<TResponse>; reply with an empty TResponse.
        var returnType = targetMethod.ReturnType;
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var responseType = returnType.GetGenericArguments()[0];
            var response = Activator.CreateInstance(responseType);
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(responseType).Invoke(null, [response]);
        }

        return null;
    }
}
