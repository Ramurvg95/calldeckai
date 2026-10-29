using DispatchAi.Domain.Memberships;

namespace DispatchAi.Application.Memberships;

/// <summary>Which businesses a dashboard user may access (access pattern AP3).</summary>
public interface IMembershipStore
{
    /// <summary>
    /// The user's active memberships. Runs before any tenant is known: the dashboard uses it to decide which tenant
    /// a request is bound to. An empty list means the user may not access any business.
    /// </summary>
    Task<IReadOnlyList<Membership>> GetActiveMembershipsAsync(string identitySubject, CancellationToken cancellationToken);

    /// <summary>Gives the user access to the <b>current</b> tenant. Repeating it updates the role and reactivates.</summary>
    Task AddToCurrentTenantAsync(string identitySubject, MembershipRole role, CancellationToken cancellationToken);

    /// <summary>Removes the user's access to the current tenant. Returns false if they had no active membership.</summary>
    Task<bool> RemoveFromCurrentTenantAsync(string identitySubject, CancellationToken cancellationToken);
}
