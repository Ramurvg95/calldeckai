using DispatchAi.Application.BusinessProfiles;
using DispatchAi.Domain.BusinessProfiles;
using DispatchAi.Domain.Tenancy;
using DispatchAi.Infrastructure.BusinessProfiles;
using DispatchAi.IntegrationTests.Persistence;

namespace DispatchAi.IntegrationTests.BusinessProfiles;

public sealed class BusinessProfileStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BusinessProfile Profile(string name) => new(
        BusinessName: name,
        TimeZoneId: "America/Chicago",
        WeeklyHours:
        [
            new(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(17, 0)),
            new(DayOfWeek.Saturday, new TimeOnly(9, 30), new TimeOnly(13, 0)),
        ],
        ServiceAreaDescription: "Springfield",
        ServicedPostalCodes: ["62701", "62702"],
        EnabledTrades: ["plumbing", "hvac"],
        Greeting: $"Thanks for calling {name}.",
        ApprovedGuidance: "The main water shut-off is usually near the water meter.",
        AdditionalInstructions: "Call customers by their first name.");

    private DynamoBusinessProfileStore StoreFor(TenantId tenantId)
    {
        var scope = fixture.ForTenant(tenantId);
        return new DynamoBusinessProfileStore(scope.Table, scope.Keys, TimeProvider.System);
    }

    [Fact]
    public async Task Saves_and_reads_back_every_field()
    {
        var store = StoreFor(new TenantId(Guid.NewGuid()));
        var saved = Profile("Main Street Plumbing");

        await store.SaveAsync(saved, Ct);
        var loaded = await store.GetAsync(Ct);

        Assert.NotNull(loaded);
        Assert.Equal(saved.BusinessName, loaded.BusinessName);
        Assert.Equal(saved.TimeZoneId, loaded.TimeZoneId);
        Assert.Equal(saved.WeeklyHours, loaded.WeeklyHours);
        Assert.Equal(saved.ServicedPostalCodes, loaded.ServicedPostalCodes);
        Assert.Equal(saved.EnabledTrades, loaded.EnabledTrades);
        Assert.Equal(saved.Greeting, loaded.Greeting);
        Assert.Equal(saved.ApprovedGuidance, loaded.ApprovedGuidance);
        Assert.Equal(saved.AdditionalInstructions, loaded.AdditionalInstructions);
    }

    [Fact]
    public async Task Saving_again_replaces_the_profile()
    {
        var store = StoreFor(new TenantId(Guid.NewGuid()));

        await store.SaveAsync(Profile("Old Name"), Ct);
        await store.SaveAsync(Profile("New Name"), Ct);

        Assert.Equal("New Name", (await store.GetAsync(Ct))!.BusinessName);
    }

    [Fact]
    public async Task Each_tenant_sees_only_its_own_profile()
    {
        var storeA = StoreFor(new TenantId(Guid.NewGuid()));
        var storeB = StoreFor(new TenantId(Guid.NewGuid()));

        await storeA.SaveAsync(Profile("Business A"), Ct);

        Assert.Null(await storeB.GetAsync(Ct));
        Assert.Equal("Business A", (await storeA.GetAsync(Ct))!.BusinessName);
    }

    [Fact]
    public async Task The_service_refuses_to_save_an_invalid_profile()
    {
        var store = StoreFor(new TenantId(Guid.NewGuid()));
        var service = new BusinessProfileService(store, new BuiltInTradeCatalog());

        var errors = await service.SaveAsync(Profile("Bad Zone") with { TimeZoneId = "Mars/Olympus" }, Ct);

        Assert.Contains(errors, e => e.Field == nameof(BusinessProfile.TimeZoneId));
        Assert.Null(await store.GetAsync(Ct));
    }

    [Fact]
    public async Task The_service_saves_a_valid_profile()
    {
        var store = StoreFor(new TenantId(Guid.NewGuid()));
        var service = new BusinessProfileService(store, new BuiltInTradeCatalog());

        Assert.Empty(await service.SaveAsync(Profile("Valid Business"), Ct));
        Assert.Equal("Valid Business", (await store.GetAsync(Ct))!.BusinessName);
    }
}
