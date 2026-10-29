using Amazon.DynamoDBv2;
using DispatchAi.Application.BusinessProfiles;
using DispatchAi.Application.Memberships;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.Infrastructure.Memberships;
using DispatchAi.Application.PhoneNumbers;
using DispatchAi.Infrastructure.BusinessProfiles;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.PhoneNumbers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers DynamoDB access. Nothing here touches the network; the client is created the first time a
    /// service that needs it is resolved, which keeps Lambda cold starts short.
    /// </summary>
    public static IServiceCollection AddDispatchPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DynamoDbOptions>()
            .Bind(configuration.GetSection(DynamoDbOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IAmazonDynamoDB>(sp =>
            DynamoDbClientFactory.Create(sp.GetRequiredService<IOptions<DynamoDbOptions>>().Value));
        services.AddSingleton<TableInitializer>();

        // Per request: they read the request's ITenantContext. The platform table has no tenant state.
        services.AddScoped<TenantKeys>();
        services.AddScoped<TenantScopedTable>();
        services.AddSingleton<PlatformTable>();

        services.AddScoped<IBusinessProfileStore, DynamoBusinessProfileStore>();
        services.AddScoped<IPhoneNumberStore, DynamoPhoneNumberStore>();
        services.AddScoped<IMembershipStore, DynamoMembershipStore>();
        services.AddScoped<ITenantStore, DynamoTenantStore>();
        services.AddSingleton<ITradeCatalog, BuiltInTradeCatalog>();

        return services;
    }
}
