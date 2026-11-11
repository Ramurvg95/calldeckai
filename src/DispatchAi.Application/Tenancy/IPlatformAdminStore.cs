namespace DispatchAi.Application.Tenancy;

/// <summary>
/// Who may use the admin area (tenant-onboarding spec): granted and revoked only by the developer commands, never from
/// the web. Being a member or owner of a business never makes someone a platform admin.
/// </summary>
public interface IPlatformAdminStore
{
    Task GrantAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>Returns false if the user was not an admin.</summary>
    Task<bool> RevokeAsync(string userSub, CancellationToken cancellationToken = default);

    /// <summary>A consistent read, so a revoke takes effect on the next request.</summary>
    Task<bool> IsAdminAsync(string userSub, CancellationToken cancellationToken = default);
}
