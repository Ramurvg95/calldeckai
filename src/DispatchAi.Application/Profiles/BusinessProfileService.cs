using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Application.Profiles;

/// <summary>The current tenant's business profile (AP4). One per tenant.</summary>
public interface IBusinessProfileStore
{
    Task SaveAsync(BusinessProfile profile, CancellationToken cancellationToken = default);

    Task<BusinessProfile?> GetAsync(CancellationToken cancellationToken = default);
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
