using DispatchAi.Domain.Tenancy;

namespace DispatchAi.Application.Tenancy;

/// <summary>
/// The tenant the current request acts for. It is set exactly once per request, only from trusted context:
/// the signed-in user's membership, or the dialled number's mapping on an authenticated Vapi request.
/// It is never set from a tenant id in a request body, query string or tool argument.
/// </summary>
public interface ITenantContext
{
    bool IsSet { get; }

    /// <summary>The current tenant. Throws if no tenant has been set for this request.</summary>
    TenantId TenantId { get; }

    /// <summary>Binds the request to a tenant. Throws if a tenant is already set, even the same one.</summary>
    void Set(TenantId tenantId);
}
