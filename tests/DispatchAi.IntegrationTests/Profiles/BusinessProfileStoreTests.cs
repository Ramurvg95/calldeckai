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

    private BusinessProfileService ServiceFor(string tenantId) =>
        new(StoreFor(tenantId), new StubTradeCatalog(), new ProfileLimits());

    private DynamoBusinessProfileStore StoreFor(string tenantId, TimeProvider? time = null)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        return new DynamoBusinessProfileStore(table, new TenantKeys(context), time ?? TimeProvider.System);
    }

    private static string NewTenant() => $"tenant-settings-{Guid.NewGuid():N}";

    // business-settings design S1: versions and the conditional replace.

    [Fact]
    public async Task Seeding_increases_the_version_and_clears_who_saved()
    {
        var store = StoreFor(NewTenant());

        await store.SaveAsync(Profile("First"), Ct);
        Assert.Equal(1, (await store.GetSavedAsync(Ct))!.Version);
        await store.ReplaceAsync(Profile("Edited"), 1, "user-1", Ct);
        await store.SaveAsync(Profile("Seeded again"), Ct);

        var saved = await store.GetSavedAsync(Ct);
        Assert.Equal(3, saved!.Version);
        Assert.Equal("Seeded again", saved.Profile.BusinessName);
        Assert.Null(saved.UpdatedBy);
    }

    [Fact]
    public async Task Replace_at_the_current_version_saves_and_records_who_and_when()
    {
        var at = new DateTimeOffset(2026, 11, 10, 15, 2, 11, TimeSpan.Zero);
        var store = StoreFor(NewTenant(), new FixedTime(at));
        await store.SaveAsync(Profile("First"), Ct);

        var result = await store.ReplaceAsync(Profile("Second"), 1, "user-1", Ct);

        var saved = await store.GetSavedAsync(Ct);
        Assert.Equal(new SavedProfile(saved!.Profile, 2, at, "user-1"), saved);
        Assert.Equal("Second", saved.Profile.BusinessName);
        Assert.Equal(2, result.Version);
    }

    [Fact]
    public async Task A_profile_saved_before_versions_is_version_0_and_can_be_replaced_once()
    {
        var tenant = NewTenant();
        await WriteUnversionedAsync(tenant, Profile("Old"));
        var store = StoreFor(tenant);

        Assert.Equal(0, (await store.GetSavedAsync(Ct))!.Version);
        Assert.Equal(BusinessType.HomeServices, (await store.GetAsync(Ct))!.BusinessType); // business-types: no type stored
        await store.ReplaceAsync(Profile("New"), 0, "user-1", Ct);

        Assert.Equal(1, (await store.GetSavedAsync(Ct))!.Version);
        await Assert.ThrowsAsync<ProfileVersionConflictException>(() => store.ReplaceAsync(Profile("Again"), 0, "user-2", Ct));
    }

    [Fact]
    public async Task Replace_at_a_stale_version_is_refused_and_nothing_is_written()
    {
        var store = StoreFor(NewTenant());
        await store.SaveAsync(Profile("First"), Ct);
        await store.ReplaceAsync(Profile("Second"), 1, "user-1", Ct);

        await Assert.ThrowsAsync<ProfileVersionConflictException>(() => store.ReplaceAsync(Profile("Stale"), 1, "user-2", Ct));

        var saved = await store.GetSavedAsync(Ct);
        Assert.Equal(("Second", 2L, "user-1"), (saved!.Profile.BusinessName, saved.Version, saved.UpdatedBy));
    }

    [Fact]
    public async Task Replace_never_creates_a_profile()
    {
        var store = StoreFor(NewTenant());

        await Assert.ThrowsAsync<ProfileVersionConflictException>(() => store.ReplaceAsync(Profile(), 0, "user-1", Ct));

        Assert.Null(await store.GetSavedAsync(Ct));
    }

    [Fact]
    public async Task Concurrent_replaces_of_the_same_version_have_exactly_one_success()
    {
        var store = StoreFor(NewTenant());
        await store.SaveAsync(Profile("First"), Ct);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            try
            {
                await store.ReplaceAsync(Profile($"Writer {i}"), 1, $"user-{i}", Ct);
                return true;
            }
            catch (ProfileVersionConflictException)
            {
                return false;
            }
        }));

        Assert.Single(attempts, ok => ok);
        Assert.Equal(2, (await store.GetSavedAsync(Ct))!.Version);
    }

    private async Task WriteUnversionedAsync(string tenantId, BusinessProfile profile)
    {
        // The item shape written before business-settings: Data only.
        await fixture.Client.PutItemAsync(new Amazon.DynamoDBv2.Model.PutItemRequest
        {
            TableName = fixture.TableName,
            Item = new()
            {
                [DispatchTable.PartitionKey] = new() { S = $"T#{tenantId}" },
                [DispatchTable.SortKey] = new() { S = DynamoBusinessProfileStore.SortKey },
                ["Data"] = new()
                {
                    S = System.Text.Json.JsonSerializer.Serialize(profile, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
                    {
                        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                    }),
                },
            },
        }, Ct);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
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
    public async Task A_restaurant_keeps_its_type()
    {
        var store = StoreFor(NewTenant());

        await store.SaveAsync(Profile("Luigi's Pizza") with { EnabledTrades = [], BusinessType = BusinessType.Restaurant }, Ct);

        Assert.Equal(BusinessType.Restaurant, (await store.GetAsync(Ct))!.BusinessType);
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
