using DispatchAi.Domain;
using DispatchAi.Domain.BusinessProfiles;

namespace DispatchAi.Application.BusinessProfiles;

/// <summary>Saves the current tenant's profile only if it passes validation.</summary>
public sealed class BusinessProfileService(IBusinessProfileStore store, ITradeCatalog trades)
{
    /// <summary>Returns the validation errors; when the list is empty the profile was saved.</summary>
    public async Task<IReadOnlyList<ValidationError>> SaveAsync(BusinessProfile profile, CancellationToken cancellationToken)
    {
        var errors = profile.Validate(trades.SupportedTrades);
        if (errors.Count == 0)
        {
            await store.SaveAsync(profile, cancellationToken);
        }

        return errors;
    }
}
