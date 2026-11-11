using Amazon.DynamoDBv2;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// Platform items that map external identifiers to tenants and are read before any tenant context exists
/// (AP1 phone mapping, AP2 E.164 uniqueness, AP3 memberships, AP9 call ids, calendar consents). Tenant-owned keys are
/// rejected.
/// </summary>
public sealed class PlatformTable(IAmazonDynamoDB client, IOptions<DynamoDbOptions> options)
    : GuardedTable(client, options.Value.TableName)
{
    public const string PhonePrefix = "PHONE#";
    public const string E164Prefix = "E164#";
    public const string UserPrefix = "USER#";
    public const string CallPrefix = "CALL#";

    /// <summary>A calendar consent in progress (calendar design C5): how the provider's redirect finds its tenant.</summary>
    public const string OAuthPrefix = "OAUTH#";

    /// <summary>
    /// A caller number that opted out of texts (caller-confirmations design T5). Platform-wide: one sender number serves
    /// every business in the pilot, so a STOP applies to all of them.
    /// </summary>
    public const string OptOutPrefix = "OPTOUT#";

    /// <summary>
    /// A business's access-control items (tenant-onboarding design O1): its members and invitations. Platform items,
    /// so a membership change is one transaction with the user's side; keys are built from the tenant context only.
    /// </summary>
    public const string TenantPrefix = "TENANT#";

    /// <summary>The list of businesses: <c>REGISTRY#TENANTS</c> / <c>{tenantId}</c>.</summary>
    public const string RegistryPrefix = "REGISTRY#";

    public const string TenantRegistryKey = RegistryPrefix + "TENANTS";

    /// <summary>An invitation's lookup by the hash of its code: <c>INVITE#{sha256}</c> / <c>INVITE</c>.</summary>
    public const string InvitePrefix = "INVITE#";

    private static readonly string[] AllowedPrefixes = [PhonePrefix, E164Prefix, UserPrefix, CallPrefix, OAuthPrefix, OptOutPrefix, TenantPrefix, RegistryPrefix, InvitePrefix];

    protected override string Scope => "the platform items (" + string.Join(", ", AllowedPrefixes) + ")";

    protected override bool AllowsGsi1 => false;

    protected override bool IsAllowedPartition(string partitionKey) =>
        AllowedPrefixes.Any(prefix => partitionKey.StartsWith(prefix, StringComparison.Ordinal) && partitionKey.Length > prefix.Length);
}
