using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Tenancy;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// Builds partition keys for tenant-owned items. The tenant always comes from <see cref="ITenantContext"/>;
/// no method accepts a tenant id, so a caller cannot build a key for another tenant by passing the wrong id.
/// </summary>
public sealed class TenantKeys(ITenantContext tenant)
{
    /// <summary>The tenant's main partition, <c>T#{tenantId}</c> (profile, customers, leads, conversations...).</summary>
    public string Partition => PrefixFor(tenant.TenantId);

    /// <summary>A sub-partition such as <c>T#{tenantId}#RES#{resourceId}</c> for a resource's slot claims.</summary>
    public string SubPartition(string kind, string id) => $"{Partition}#{Segment(kind)}#{Segment(id)}";

    /// <summary>A secondary-index partition such as <c>T#{tenantId}#CONV</c> for newest-first listings.</summary>
    public string IndexPartition(string name) => $"{Partition}#{Segment(name)}";

    internal static string PrefixFor(TenantId tenantId) => $"T#{tenantId}";

    /// <summary>
    /// True if <paramref name="key"/> is the tenant's partition or one of its sub-partitions. The <c>#</c> boundary
    /// check stops a key such as <c>T#{tenantId}x</c> from passing as the tenant's own.
    /// </summary>
    internal static bool BelongsTo(string key, TenantId tenantId)
    {
        var prefix = PrefixFor(tenantId);
        return key == prefix || key.StartsWith(prefix + "#", StringComparison.Ordinal);
    }

    private static string Segment(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Contains('#'))
        {
            throw new ArgumentException($"Key segment '{value}' must be non-empty and must not contain '#'.", nameof(value));
        }

        return value;
    }
}
