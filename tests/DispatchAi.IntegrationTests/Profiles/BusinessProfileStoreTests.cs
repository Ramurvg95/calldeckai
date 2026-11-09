using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Profiles;

/// <summary>business-profile spec: profile scenarios, through the service and the DynamoDB store.</summary>
public sealed class BusinessProfileStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BusinessProfileService ServiceFor(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var store = new DynamoBusinessProfileStore(table, new TenantKeys(context));
        return new BusinessProfileService(store, new StubTradeCatalog(), new ProfileLimits());
    }

    private static BusinessProfile Profile(string name = "Main Street Plumbing") => new(
        BusinessName: name,
        TimeZone: "America/Chicago",
        Hours: [new(DayOfWeek.Monday, new(8, 0), new(17, 0))],
        ServiceAreaDescription: "Springfield",
        ServicedPostalCodes: ["62701"],
        Greeting: "Thanks for calling.",
        ApprovedGuidance: "The main shut-off valve is usually near the water meter.",
        AdditionalInstructions: "",
        EnabledTrades: ["plumbing", "hvac"]);

    [Fact]
    public async Task Saved_profile_round_trips()
    {
        var service = ServiceFor("tenant-roundtrip");
        var profile = Profile() with
        {
            NotificationEmails = ["owner@example.com", "office@example.com"],
            TransferNumber = "+12175550199",
            TransferHours = [new(DayOfWeek.Monday, new(9, 0), new(16, 0))],
        };

        await service.SaveAsync(profile, Ct);
        var loaded = await service.GetAsync(Ct);

        Assert.NotNull(loaded);
        Assert.Equal(profile.BusinessName, loaded.BusinessName);
        Assert.Equal(profile.Hours, loaded.Hours);
        Assert.Equal(profile.ServicedPostalCodes, loaded.ServicedPostalCodes);
        Assert.Equal(profile.EnabledTrades, loaded.EnabledTrades);
        Assert.Equal(profile.NotificationEmails, loaded.NotificationEmails);
        Assert.Equal(profile.TransferNumber, loaded.TransferNumber);
        Assert.Equal(profile.TransferHours, loaded.TransferHours);
    }

    [Fact]
    public async Task Saving_again_replaces_the_single_profile()
    {
        var service = ServiceFor("tenant-replace");

        await service.SaveAsync(Profile("First Name"), Ct);
        await service.SaveAsync(Profile("Second Name"), Ct);

        Assert.Equal("Second Name", (await service.GetAsync(Ct))!.BusinessName);
    }

    [Fact]
    public async Task Profiles_are_per_tenant()
    {
        await ServiceFor("tenant-a-profile").SaveAsync(Profile("A Plumbing"), Ct);

        Assert.Null(await ServiceFor("tenant-b-profile").GetAsync(Ct));
    }

    public static TheoryData<string, string> InvalidProfiles => new()
    {
        { "invalid time zone", "timeZone" },
        { "end before start", "hours[0]" },
        { "over-long instructions", "additionalInstructions" },
        { "no trade", "enabledTrades" },
        { "unknown trade", "enabledTrades" },
        { "invalid notification address", "notificationEmails" },
    };

    [Theory]
    [MemberData(nameof(InvalidProfiles))]
    public async Task Invalid_profile_is_rejected_and_nothing_is_stored(string scenario, string field)
    {
        var tenantId = $"tenant-invalid-{Guid.NewGuid():N}";
        var profile = scenario switch
        {
            "invalid time zone" => Profile() with { TimeZone = "Mars/Olympus" },
            "end before start" => Profile() with { Hours = [new(DayOfWeek.Monday, new(17, 0), new(8, 0))] },
            "over-long instructions" => Profile() with { AdditionalInstructions = new string('x', 1001) },
            "no trade" => Profile() with { EnabledTrades = [] },
            "unknown trade" => Profile() with { EnabledTrades = ["roofing"] },
            "invalid notification address" => Profile() with { NotificationEmails = ["owner(at)example"] },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        var service = ServiceFor(tenantId);

        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => service.SaveAsync(profile, Ct));

        Assert.Contains(ex.Errors, e => e.Field == field);
        Assert.Null(await service.GetAsync(Ct));
    }
}

internal sealed class StubTradeCatalog : ITradeCatalog
{
    public IReadOnlySet<string> KnownTrades { get; } = new HashSet<string> { "plumbing", "hvac", "electrical" };
}
