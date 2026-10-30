using System.Reflection;
using Amazon.DynamoDBv2;

namespace DispatchAi.UnitTests.Persistence;

/// <summary>
/// A stand-in for <see cref="IAmazonDynamoDB"/> that records every call and answers with an empty response, so tests
/// can prove whether a request reached the SDK. Built with <see cref="DispatchProxy"/> instead of a mocking library.
/// </summary>
public class RecordingDynamoDbClient : DispatchProxy
{
    public List<(string Method, object? Request)> Calls { get; } = [];

    public static (IAmazonDynamoDB Client, RecordingDynamoDbClient Recorder) Create()
    {
        var client = Create<IAmazonDynamoDB, RecordingDynamoDbClient>();
        return (client, (RecordingDynamoDbClient)(object)client);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        Calls.Add((targetMethod.Name, args is { Length: > 0 } ? args[0] : null));

        var returnType = targetMethod.ReturnType;
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var responseType = returnType.GetGenericArguments()[0];
            var fromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(responseType);
            return fromResult.Invoke(null, [Activator.CreateInstance(responseType)]);
        }

        return null;
    }
}
