using DispatchAi.Application.BusinessProfiles;
using DispatchAi.Application.Memberships;
using DispatchAi.Application.PhoneNumbers;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain;
using DispatchAi.Domain.BusinessProfiles;
using DispatchAi.Domain.Memberships;
using DispatchAi.Domain.PhoneNumbers;
using DispatchAi.Domain.Tenancy;

namespace DispatchAi.Application.Seeding;

public sealed record SeedMember(string IdentitySubject, MembershipRole Role);

/// <summary>A complete business to set up for development: the contents of a seed file such as seed/demo-tenant.json.</summary>
public sealed record TenantSeed(
    Guid TenantId,
    string Name,
    BusinessProfile Profile,
    PhoneNumberAssignment PhoneNumber,
    IReadOnlyList<SeedMember> Members);

/// <summary>
/// Creates or updates a business from a <see cref="TenantSeed"/>. Everything is validated before anything is
/// written, and every write is idempotent, so running the same seed again changes nothing.
/// Use a fresh dependency-injection scope per seed: it binds that scope's tenant context to the seed's tenant.
/// </summary>
public sealed class TenantSeeder(
    ITenantContext tenantContext,
    ITenantStore tenants,
    BusinessProfileService profiles,
    ITradeCatalog trades,
    IPhoneNumberStore phoneNumbers,
    IMembershipStore memberships)
{
    /// <summary>Returns validation errors; when the list is empty the seed was applied.</summary>
    public async Task<IReadOnlyList<ValidationError>> ApplyAsync(TenantSeed seed, CancellationToken cancellationToken)
    {
        var errors = Validate(seed);
        if (errors.Count > 0)
        {
            return errors;
        }

        tenantContext.Set(new TenantId(seed.TenantId));

        await tenants.EnsureCurrentTenantAsync(seed.Name, cancellationToken);
        await profiles.SaveAsync(seed.Profile, cancellationToken);

        if (await phoneNumbers.AssignAsync(seed.PhoneNumber, cancellationToken) == PhoneAssignmentOutcome.AlreadyAssignedElsewhere)
        {
            return [new ValidationError(nameof(TenantSeed.PhoneNumber),
                $"Phone number {seed.PhoneNumber.E164} ({seed.PhoneNumber.ProviderNumberId}) belongs to another business.")];
        }

        foreach (var member in seed.Members)
        {
            await memberships.AddToCurrentTenantAsync(member.IdentitySubject, member.Role, cancellationToken);
        }

        return [];
    }

    private List<ValidationError> Validate(TenantSeed seed)
    {
        var errors = new List<ValidationError>();

        if (seed.TenantId == Guid.Empty)
        {
            errors.Add(new(nameof(TenantSeed.TenantId), "A fixed, non-empty tenant id is required so the seed is repeatable."));
        }

        if (string.IsNullOrWhiteSpace(seed.Name))
        {
            errors.Add(new(nameof(TenantSeed.Name), "A tenant name is required."));
        }

        if (seed.Profile is null)
        {
            errors.Add(new(nameof(TenantSeed.Profile), "A business profile is required."));
        }
        else
        {
            errors.AddRange(seed.Profile.Validate(trades.SupportedTrades)
                .Select(e => e with { Field = $"{nameof(TenantSeed.Profile)}.{e.Field}" }));
        }

        if (seed.PhoneNumber is null)
        {
            errors.Add(new(nameof(TenantSeed.PhoneNumber), "A phone number is required."));
        }
        else
        {
            errors.AddRange(seed.PhoneNumber.Validate()
                .Select(e => e with { Field = $"{nameof(TenantSeed.PhoneNumber)}.{e.Field}" }));
        }

        foreach (var member in seed.Members ?? [])
        {
            if (Membership.ValidateIdentitySubject(member.IdentitySubject) is { } error)
            {
                errors.Add(error with { Field = $"{nameof(TenantSeed.Members)}.{error.Field}" });
            }
        }

        return errors;
    }
}
