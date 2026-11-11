using System.Text.Json;
using System.Text.Json.Serialization;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Domain.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.Infrastructure.Seeding;

/// <summary>A version-controlled seed file (<c>seed/*.json</c>). It must contain no secrets.</summary>
/// <param name="MemberUserSubs">Dashboard users (JWT <c>sub</c>) made members of the tenant.</param>
/// <param name="TradeConfigurations">Optional per-trade customisation; a trade without one uses the platform definition.</param>
public sealed record SeedDocument(
    string TenantId,
    BusinessProfile Profile,
    IReadOnlyList<PhoneNumberAssignment> PhoneNumbers,
    IReadOnlyList<string> MemberUserSubs,
    IReadOnlyList<TenantTradeConfiguration>? TradeConfigurations = null);

/// <summary>
/// Creates or updates a tenant from a seed file through the normal services, so seeded data passes the same
/// validation as anything else. Every step is an upsert keyed by the file's ids, so running it again changes nothing.
/// </summary>
public sealed class TenantSeeder(IServiceScopeFactory scopes)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // snake_case enums match the definition files ("offer_booking"); day names still read case-insensitively.
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static SeedDocument Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<SeedDocument>(stream, Json)
            ?? throw new InvalidDataException($"Seed file '{path}' is empty.");
    }

    /// <returns>The profile version written. Seeding overwrites settings edited in the dashboard (business-settings).</returns>
    public async Task<long> SeedAsync(SeedDocument seed, CancellationToken cancellationToken = default)
    {
        // A fresh scope gets a fresh tenant context, which is set from the file exactly once.
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().Set(seed.TenantId);

        await services.GetRequiredService<BusinessProfileService>().SaveAsync(seed.Profile, cancellationToken);

        var tradeConfigurations = services.GetRequiredService<TradeConfigurationService>();
        foreach (var configuration in seed.TradeConfigurations ?? [])
        {
            await tradeConfigurations.SaveAsync(configuration, cancellationToken);
        }



        // Registered by name, so seeded businesses are listed in the admin area like created ones (tenant-onboarding).
        var registry = services.GetRequiredService<ITenantRegistry>();
        await registry.UpsertAsync(seed.TenantId, seed.Profile.BusinessName, seed.Profile.BusinessType, cancellationToken);

        var phoneNumbers = services.GetRequiredService<PhoneNumberService>();
        foreach (var number in seed.PhoneNumbers ?? [])
        {
            await phoneNumbers.AssignAsync(number, cancellationToken);
            await registry.SetPhoneNumberAsync(seed.TenantId, number.E164, cancellationToken);
        }

        var memberships = services.GetRequiredService<IMembershipStore>();
        foreach (var userSub in seed.MemberUserSubs ?? [])
        {
            await memberships.AddMemberAsync(userSub, cancellationToken);
        }

        return (await services.GetRequiredService<IBusinessProfileStore>().GetSavedAsync(cancellationToken))!.Version;
    }
}
