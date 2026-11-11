namespace DispatchAi.Application.Tenancy;

/// <summary>A member's role in a business (business-team spec).</summary>
public enum MemberRole
{
    /// <summary>Everything, including settings, the calendar and the team.</summary>
    Owner,

    /// <summary>Calls, the overview and the calendar; settings read-only.</summary>
    Staff,
}

/// <param name="Role">Null for a membership made before roles existed: it is an owner (tenant-onboarding design O1).</param>
public sealed record Membership(string TenantId, MemberRole? Role)
{
    public MemberRole EffectiveRole => Role ?? MemberRole.Owner;
}

/// <summary>A member as the business sees it.</summary>
public sealed record BusinessMember(string UserSub, MemberRole Role, string? Email, DateTimeOffset? JoinedAtUtc);

public enum MemberRemoval
{
    Removed,
    NotFound,

    /// <summary>The member is the business's last owner; nothing changed.</summary>
    LastOwner,
}

/// <summary>
/// Links dashboard users (the JWT <c>sub</c> claim) to tenants (AP3, design D12). Add, deactivate, remove and list act
/// for the current tenant; the lookups by user run before any tenant context exists and are what establish it.
/// </summary>
public interface IMembershipStore
{
    /// <summary>
    /// Makes the user an active member of the current tenant with this role. Adding an existing member reactivates it
    /// and sets the role. The business's owner count follows.
    /// </summary>
    Task AddMemberAsync(string userSub, MemberRole role, string? email, CancellationToken cancellationToken = default);

    /// <summary>Deactivates the user's membership in the current tenant. Returns false if there was none.</summary>
    Task<bool> DeactivateMemberAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>Deactivates a member, unless they are the business's last owner (business-team spec).</summary>
    Task<MemberRemoval> RemoveMemberAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>The tenants the user is an active member of; empty for an unknown user.</summary>
    Task<IReadOnlyList<string>> ListActiveTenantIdsAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>The user's active memberships, with their roles.</summary>
    Task<IReadOnlyList<Membership>> ListActiveMembershipsAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>The current tenant's active members.</summary>
    Task<IReadOnlyList<BusinessMember>> ListMembersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes a membership made before roles existed (design O1): makes it an owner, writes the business-side item
    /// and counts the owner. Does nothing if it was already completed, so it is safe to run twice at once.
    /// </summary>
    Task CompleteLegacyMembershipAsync(string userSub, CancellationToken cancellationToken = default);
}

public static class MembershipStoreExtensions
{
    /// <summary>Adds an owner with no known email: the seed's members, and tests.</summary>
    public static Task AddMemberAsync(this IMembershipStore store, string userSub, CancellationToken cancellationToken = default) =>
        store.AddMemberAsync(userSub, MemberRole.Owner, null, cancellationToken);
}
