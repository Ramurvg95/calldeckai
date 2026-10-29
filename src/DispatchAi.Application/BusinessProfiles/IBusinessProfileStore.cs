using DispatchAi.Domain.BusinessProfiles;

namespace DispatchAi.Application.BusinessProfiles;

/// <summary>Stores the current tenant's business profile (access pattern AP4). The tenant comes from ITenantContext.</summary>
public interface IBusinessProfileStore
{
    Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken);

    /// <summary>Creates or replaces the profile. Callers validate first; see <see cref="BusinessProfileService"/>.</summary>
    Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken);
}
