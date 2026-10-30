namespace DispatchAi.Infrastructure.Persistence;

/// <summary>Configuration section <c>DynamoDb</c>.</summary>
public sealed class DynamoDbOptions
{
    public const string SectionName = "DynamoDb";

    /// <summary>
    /// Endpoint of DynamoDB Local, for example <c>http://localhost:8000</c>. Leave unset in AWS, where the SDK uses the
    /// regional endpoint and the Lambda role's credentials.
    /// </summary>
    public string? ServiceUrl { get; set; }

    /// <summary>The single application table (design D7), for example <c>dispatch-local</c>.</summary>
    public string TableName { get; set; } = "";

    public string Region { get; set; } = "us-east-1";
}
