using DispatchAi.Application.Tenancy;

namespace DispatchAi.Infrastructure.Persistence;

/// <summary>
/// The only place tenant-owned partition keys are built (design D6). The tenant id always comes from
/// <see cref="ITenantContext"/>; nothing here accepts one as a parameter.
/// </summary>
public sealed class TenantKeys(ITenantContext tenant)
{
    public const string Prefix = "T#";

    /// <summary><c>T#{tenantId}</c>: profile, trade configuration, customers, leads, appointments, conversations.</summary>
    public string Tenant => Prefix + tenant.TenantId;

    /// <summary><c>T#{tenantId}#RES#{resourceId}</c>: a resource's slot claims (AP6).</summary>
    public string Resource(string resourceId) => Partition("RES", resourceId);

    /// <summary><c>T#{tenantId}#CONV</c>: GSI1 partition listing conversations newest first (AP10).</summary>
    public string ConversationList => Partition("CONV");

    /// <summary><c>T#{tenantId}#seg1#seg2…</c>. Segments must be non-empty and must not contain <c>#</c>.</summary>
    public string Partition(params ReadOnlySpan<string> segments)
    {
        var key = Tenant;
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment.Contains('#'))
            {
                throw new ArgumentException($"Key segment '{segment}' must be non-empty and must not contain '#'.", nameof(segments));
            }

            key += "#" + segment;
        }

        return key;
    }

    /// <summary>
    /// True when <paramref name="partitionKey"/> is <c>T#{tenantId}</c> or starts with <c>T#{tenantId}#</c>. The
    /// separator check matters: tenant <c>abc</c> must not match <c>T#abcd</c>.
    /// </summary>
    public static bool BelongsTo(string partitionKey, string tenantId)
    {
        var own = Prefix + tenantId;
        return partitionKey == own || partitionKey.StartsWith(own + "#", StringComparison.Ordinal);
    }
}
