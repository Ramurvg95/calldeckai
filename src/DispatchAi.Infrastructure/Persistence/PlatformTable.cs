using Amazon.DynamoDBv2;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// Table access for platform items that are looked up <i>before</i> a tenant is known: phone-number mappings,
/// number uniqueness, user memberships and the provider-call index. It can never touch tenant-owned items.
/// </summary>
public sealed class PlatformTable(IAmazonDynamoDB dynamoDb, IOptions<DynamoDbOptions> options)
    : GuardedTable(dynamoDb, options)
{
    /// <summary>Partition prefixes of platform items (design D7: AP1, AP2, AP3, AP9).</summary>
    public static readonly IReadOnlyList<string> AllowedPrefixes = ["PHONE#", "E164#", "USER#", "CALL#"];

    protected override void EnsureAllowed(string partitionKey)
    {
        if (!AllowedPrefixes.Any(prefix => partitionKey.StartsWith(prefix, StringComparison.Ordinal)))
        {
            throw new DataIsolationException(
                $"Blocked a request for partition '{partitionKey}': the platform table only accepts " +
                $"{string.Join(", ", AllowedPrefixes)} items.");
        }
    }
}
