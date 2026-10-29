using DispatchAi.Domain.Tenancy;

namespace DispatchAi.Application.Tenancy;

/// <summary>Per-request implementation of <see cref="ITenantContext"/>. Register it with a scoped lifetime.</summary>
public sealed class TenantContext : ITenantContext
{
    private TenantId? _tenantId;

    public bool IsSet => _tenantId.HasValue;

    public TenantId TenantId => _tenantId ?? throw new InvalidOperationException(
        "No tenant is set for this request. Tenant-owned data can only be accessed after the request is bound " +
        "to a tenant by authentication or by the Vapi phone-number mapping.");

    public void Set(TenantId tenantId)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("A tenant id cannot be empty.", nameof(tenantId));
        }

        // Setting it twice usually means two code paths disagree about who the caller is, so fail loudly
        // rather than let the second one silently win.
        if (_tenantId.HasValue)
        {
            throw new InvalidOperationException("The tenant for this request is already set and cannot be changed.");
        }

        _tenantId = tenantId;
    }
}
