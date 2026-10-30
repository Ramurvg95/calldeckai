namespace DispatchAi.Application.Tenancy;

/// <summary>
/// Links dashboard users (the JWT <c>sub</c> claim) to tenants (AP3, design D12). Add and deactivate act for the
/// current tenant; the lookup runs before any tenant context exists and is what establishes it.
/// </summary>
public interface IMembershipStore
{
    /// <summary>Makes the user an active member of the current tenant. Adding an existing member reactivates it.</summary>
    Task AddMemberAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>Deactivates the user's membership in the current tenant. Returns false if there was none.</summary>
    Task<bool> DeactivateMemberAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>The tenants the user is an active member of; empty for an unknown user.</summary>
    Task<IReadOnlyList<string>> ListActiveTenantIdsAsync(string userSub, CancellationToken cancellationToken = default);
}
