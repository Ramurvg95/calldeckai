using System.Text.RegularExpressions;

namespace DispatchAi.Application.Tenancy;

/// <summary>
/// The tenant the current request acts for (design D6). Set exactly once per request from trusted context only:
/// the authenticated user's membership, or the dialled number's phone mapping. Never from request input.
/// </summary>
public interface ITenantContext
{
    bool IsSet { get; }

    /// <exception cref="InvalidOperationException">No tenant context has been established.</exception>
    string TenantId { get; }

    /// <exception cref="InvalidOperationException">The context is already set.</exception>
    /// <exception cref="ArgumentException">The id is not a valid tenant id.</exception>
    void Set(string tenantId);
}

public sealed partial class TenantContext : ITenantContext
{
    private string? _tenantId;

    public bool IsSet => _tenantId is not null;

    public string TenantId => _tenantId
        ?? throw new InvalidOperationException("No tenant context is established for this request.");

    public void Set(string tenantId)
    {
        if (!IsValidTenantId(tenantId))
        {
            throw new ArgumentException($"'{tenantId}' is not a valid tenant id.", nameof(tenantId));
        }

        if (_tenantId is not null)
        {
            throw new InvalidOperationException("The tenant context is already set for this request and cannot be changed.");
        }

        _tenantId = tenantId;
    }

    /// <summary>
    /// Letters, digits, <c>-</c> and <c>_</c>, up to 64 characters. In particular no <c>#</c>, which separates key
    /// segments: a tenant id containing it could otherwise name another tenant's key prefix.
    /// </summary>
    public static bool IsValidTenantId(string? tenantId) => tenantId is not null && TenantIdPattern().IsMatch(tenantId);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex TenantIdPattern();
}
