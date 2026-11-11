using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Application.Profiles;

/// <summary>The current tenant's business profile (AP4). One per tenant.</summary>
public interface IBusinessProfileStore
{
    /// <summary>Overwrites the profile whatever its version, and increases the version (the seed command's save).</summary>
    Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken = default);

    Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>The profile with its version and last change (business-settings design S1).</summary>
    Task<SavedProfile?> GetSavedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces an existing profile only if it is still at <paramref name="expectedVersion"/> (0: saved before versions
    /// existed), recording who saved it.
    /// </summary>
    /// <exception cref="ProfileVersionConflictException">The profile is missing or was saved since that version; nothing was stored.</exception>
    Task<SavedProfile> ReplaceAsync(BusinessProfile profile, long expectedVersion, string updatedBy, CancellationToken cancellationToken = default);
}

/// <param name="Version">0 for a profile saved before versions existed.</param>
/// <param name="UpdatedBy">The member's user id, or null when saved by the seed command.</param>
public sealed record SavedProfile(BusinessProfile Profile, long Version, DateTimeOffset? UpdatedAtUtc, string? UpdatedBy);

public sealed class ProfileVersionConflictException(long expectedVersion)
    : InvalidOperationException($"The business profile is no longer at version {expectedVersion}.")
{
    public long ExpectedVersion { get; } = expectedVersion;
}

/// <summary>Trades that have a platform workflow definition.</summary>
public interface ITradeCatalog
{
    IReadOnlySet<string> KnownTrades { get; }
}

public sealed class BusinessProfileService(IBusinessProfileStore store, ITradeCatalog trades, ProfileLimits limits)
{
    /// <exception cref="ValidationFailedException">The profile is invalid; nothing was stored.</exception>
    public async Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken = default)
    {
        var errors = BusinessProfileValidator.Validate(profile, trades.KnownTrades, limits);
        if (errors.Count > 0)
        {
            throw new ValidationFailedException(errors);
        }

        await store.SaveAsync(profile, cancellationToken);
    }

    public Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken = default) => store.GetAsync(cancellationToken);
}
