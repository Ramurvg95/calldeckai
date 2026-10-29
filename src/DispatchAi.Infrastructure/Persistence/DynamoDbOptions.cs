using System.ComponentModel.DataAnnotations;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>Settings bound from the <c>DynamoDb</c> configuration section.</summary>
public sealed class DynamoDbOptions
{
    public const string SectionName = "DynamoDb";

    /// <summary>The single table that holds all application data (design D7).</summary>
    [Required]
    public string TableName { get; set; } = string.Empty;

    /// <summary>AWS Region of the table. DynamoDB Local only uses it for request signing.</summary>
    [Required]
    public string Region { get; set; } = "us-east-1";

    /// <summary>
    /// Endpoint of DynamoDB Local, for example <c>http://localhost:8000</c>. Leave empty in AWS to use the
    /// regional DynamoDB endpoint.
    /// </summary>
    public string? ServiceUrl { get; set; }
}
