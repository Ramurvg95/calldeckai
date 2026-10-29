namespace DispatchAi.Application.Tenancy;

public sealed record TenantRecord(string Name, string Status);

/// <summary>The current tenant's own record: its name and status (design D7, "tenants").</summary>
public interface ITenantStore
{
    /// <summary>Creates the current tenant's record, or updates its name. Status and creation time are kept.</summary>
    Task EnsureCurrentTenantAsync(string name, CancellationToken cancellationToken);

    Task<TenantRecord?> GetCurrentAsync(CancellationToken cancellationToken);
}
