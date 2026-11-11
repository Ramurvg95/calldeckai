namespace DispatchAi.Application.Tenancy;

/// <param name="Name">Null for a business that has members but was never registered by name (tests, old data).</param>
/// <param name="PhoneNumber">The business's assistant number (E.164), as last assigned through the admin area or seed.</param>
public sealed record TenantRecord(string TenantId, string? Name, DateTimeOffset? CreatedAtUtc, string? CreatedBy, int OwnerCount, string? PhoneNumber = null);

public sealed class TenantExistsException(string tenantId) : InvalidOperationException($"A business with the id '{tenantId}' already exists.");

/// <summary>The list of businesses on the platform (tenant-onboarding design O1), for the admin area.</summary>
public interface ITenantRegistry
{
    /// <summary>Registers a new business.</summary>
    /// <exception cref="TenantExistsException">The id is taken; nothing changed.</exception>
    Task CreateAsync(string tenantId, string name, string createdBy, CancellationToken cancellationToken = default);

    /// <summary>Registers the business, or renames it, keeping its owner count (the seed command).</summary>
    Task UpsertAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    /// <summary>Records the business's assistant number, for the admin list. Routing uses the phone mappings, not this.</summary>
    Task SetPhoneNumberAsync(string tenantId, string e164, CancellationToken cancellationToken = default);

    Task<TenantRecord?> GetAsync(string tenantId, CancellationToken cancellationToken = default);

    /// <summary>Every business, by name.</summary>
    Task<IReadOnlyList<TenantRecord>> ListAsync(CancellationToken cancellationToken = default);
}
