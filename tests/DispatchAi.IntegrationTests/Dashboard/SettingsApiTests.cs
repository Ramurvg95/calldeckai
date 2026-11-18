using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>business-settings spec: viewing and saving the settings through the real API.</summary>
public sealed class SettingsApiTests(SettingsApiTests.Host host) : IClassFixture<SettingsApiTests.Host>
{
    private readonly DynamoDbTableFixture _table = host.Table;
    private readonly VapiWebhookTests.LogCapture _logs = host.Logs;
    private readonly DashboardTestHost _host = host.Dashboard;

    /// <summary>
    /// One API host for the whole class: a host per test (one per test instance) watches its configuration files
    /// each time, and the suite then runs out of inotify instances (limit 128 in WSL).
    /// </summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _factory = new();

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public DashboardTestHost Dashboard { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            Dashboard = new DashboardTestHost(_factory, Table, Logs);
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await Table.DisposeAsync();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BusinessProfile Profile(string name = "Main Street Plumbing") => new(
        BusinessName: name,
        TimeZone: "America/Chicago",
        Hours: [new(DayOfWeek.Monday, new(8, 0), new(17, 0))],
        ServiceAreaDescription: "Springfield",
        ServicedPostalCodes: ["62701"],
        Greeting: "Thanks for calling. How can I help?",
        ApprovedGuidance: "",
        AdditionalInstructions: "",
        EnabledTrades: ["plumbing"]);

    private DynamoBusinessProfileStore Store(string tenantId)
    {
        var context = _host.Context(tenantId);
        return new DynamoBusinessProfileStore(new TenantScopedTable(_table.Client, context, _host.Options), new TenantKeys(context), TimeProvider.System);
    }

    /// <summary>A seeded tenant with one member; more members with <see cref="MemberAsync"/>.</summary>
    private async Task<(string TenantId, string User, string Token)> TenantAsync(BusinessProfile? profile = null)
    {
        var tenantId = DashboardTestHost.NewId("tenant");
        await Store(tenantId).SaveAsync(profile ?? Profile(), Ct);
        var (user, token) = await MemberAsync(tenantId);
        return (tenantId, user, token);
    }

    private async Task<(string User, string Token)> MemberAsync(string tenantId)
    {
        var user = DashboardTestHost.NewId("user");
        await _host.Memberships(tenantId).AddMemberAsync(user, Ct);
        return (user, DashboardTestHost.Token(user));
    }

    private async Task<(HttpStatusCode Status, JsonNode Body, string Raw)> GetAsync(string token, string path = SettingsPath)
    {
        using var response = await _host.Client.SendAsync(_host.Get(path, token), Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, JsonNode.Parse(raw)!, raw);
    }

    private async Task<(HttpStatusCode Status, JsonNode Body)> PutAsync(string token, long version, JsonNode settings)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, SettingsPath)
        {
            Content = new StringContent(new JsonObject { ["version"] = version, ["settings"] = settings.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _host.Client.SendAsync(request, Ct);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!);
    }

    private const string SettingsPath = "/api/settings";

    /// <summary>The settings as GET returns them, ready to change and PUT back.</summary>
    private async Task<(long Version, JsonNode Settings)> CurrentAsync(string token)
    {
        var (status, body, _) = await GetAsync(token);
        Assert.Equal(HttpStatusCode.OK, status);
        return (body["version"]!.GetValue<long>(), body["settings"]!.DeepClone());
    }

    // --- spec: "A member can view the business's settings" ---

    [Fact]
    public async Task Settings_shown()
    {
        var (_, _, token) = await TenantAsync(Profile() with { NotificationEmails = ["owner@example.com"] });

        var (status, body, _) = await GetAsync(token);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, body["version"]!.GetValue<long>());
        Assert.Null(body["updatedBy"]);
        var settings = body["settings"]!;
        Assert.Equal("Main Street Plumbing", settings["businessName"]!.GetValue<string>());
        Assert.Equal("""[{"day":"monday","opens":"08:00","closes":"17:00"}]""", settings["hours"]!.ToJsonString());
        Assert.Equal("""["owner@example.com"]""", settings["notificationEmails"]!.ToJsonString());
        Assert.Null(settings["transferNumber"]);
        Assert.Equal("""["electrical","hvac","plumbing"]""", body["availableTrades"]!.ToJsonString());
        Assert.Equal(300, body["limits"]!["greeting"]!.GetValue<int>());
        Assert.Equal(5, body["limits"]!["notificationEmails"]!.GetValue<int>());
    }

    [Fact]
    public async Task Greeting_preview_includes_the_AI_disclosure()
    {
        var (_, _, token) = await TenantAsync();

        var (_, body, _) = await GetAsync(token);

        Assert.Equal("Hi, you've reached the AI assistant for Main Street Plumbing. Thanks for calling. How can I help?", body["greetingAsSpoken"]!.GetValue<string>());
    }

    [Fact]
    public async Task Another_tenants_settings_are_never_returned()
    {
        var (_, _, tokenA) = await TenantAsync(Profile("A Plumbing"));
        var (tenantB, _, _) = await TenantAsync(Profile("B Heating"));

        var (status, body, raw) = await GetAsync(tokenA, $"{SettingsPath}?tenantId={tenantB}&tenant={tenantB}");
        using var withHeader = await _host.Client.SendAsync(_host.Get(SettingsPath, tokenA, tenantHeader: tenantB), Ct);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("A Plumbing", body["settings"]!["businessName"]!.GetValue<string>());
        Assert.DoesNotContain("B Heating", raw, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, withHeader.StatusCode);
    }

    [Fact]
    public async Task A_business_without_settings_gets_404()
    {
        var tenantId = DashboardTestHost.NewId("tenant");
        var (_, token) = await MemberAsync(tenantId);

        var (getStatus, _, _) = await GetAsync(token);
        var (putStatus, _) = await PutAsync(token, 0, new JsonObject { ["businessName"] = "New" });

        Assert.Equal(HttpStatusCode.NotFound, getStatus);
        Assert.Equal(HttpStatusCode.NotFound, putStatus);
        Assert.Null(await Store(tenantId).GetSavedAsync(Ct));
    }

    // --- spec: "Settings are saved whole, validated as today" ---

    // natural-greeting: switched off and saved, kept by a save that leaves it out, and the preview follows it.
    [Fact]
    public async Task The_AI_announcement_can_be_switched_off_and_stays_off()
    {
        var (tenantId, _, token) = await TenantAsync();
        var (version, settings) = await CurrentAsync(token);
        Assert.True(settings["announceAi"]!.GetValue<bool>()); // on by default
        settings["announceAi"] = false;

        var (status, body) = await PutAsync(token, version, settings);
        settings.AsObject().Remove("announceAi"); // an older page that does not know the setting
        var (againStatus, again) = await PutAsync(token, version + 1, settings);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (status, againStatus));
        Assert.Equal("Thanks for calling. How can I help?", body["greetingAsSpoken"]!.GetValue<string>());
        Assert.False(again["settings"]!["announceAi"]!.GetValue<bool>());
        Assert.False((await Store(tenantId).GetSavedAsync(Ct))!.Profile.AnnounceAi);
    }

    [Fact]
    public async Task Valid_change_saved()
    {
        var (tenantId, user, token) = await TenantAsync();
        var (_, otherToken) = await MemberAsync(tenantId);
        var (version, settings) = await CurrentAsync(token);
        settings["hours"] = JsonNode.Parse("""[{"day":"monday","opens":"07:30","closes":"12:00"},{"day":"monday","opens":"13:00","closes":"18:00"},{"day":"saturday","opens":"09:00","closes":"13:00"}]""");

        var before = DateTimeOffset.UtcNow;
        var (status, body) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, body["version"]!.GetValue<long>());
        Assert.Equal("self", body["updatedBy"]!.GetValue<string>());
        var saved = await Store(tenantId).GetSavedAsync(Ct);
        Assert.Equal(
            [new(DayOfWeek.Monday, new(7, 30), new(12, 0)), new(DayOfWeek.Monday, new(13, 0), new(18, 0)), new(DayOfWeek.Saturday, new(9, 0), new(13, 0))],
            saved!.Profile.Hours);
        Assert.Equal((2L, user), (saved.Version, saved.UpdatedBy));
        Assert.InRange(saved.UpdatedAtUtc!.Value, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));

        // Another member sees who saved only as "another member": never that member's user id.
        var (_, seenByOther, raw) = await GetAsync(otherToken);
        Assert.Equal("other", seenByOther["updatedBy"]!.GetValue<string>());
        Assert.DoesNotContain(user, raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_change_refused_by_field()
    {
        var (tenantId, _, token) = await TenantAsync();
        var (version, settings) = await CurrentAsync(token);
        settings["notificationEmails"] = new JsonArray("owner(at)example");
        settings["transferNumber"] = "555-0199";

        var (status, body) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        var errors = body["errors"]!.AsObject();
        Assert.Equal(["notificationEmails", "transferNumber"], errors.Select(e => e.Key).Order(StringComparer.Ordinal));
        Assert.Contains("not a valid email address", errors["notificationEmails"]![0]!.GetValue<string>(), StringComparison.Ordinal);
        var saved = await Store(tenantId).GetSavedAsync(Ct);
        Assert.Equal(1, saved!.Version);
        Assert.Null(saved.Profile.TransferNumber);
        Assert.Empty(saved.Profile.NotificationEmails);
    }

    [Fact]
    public async Task A_malformed_time_is_an_error_on_its_interval()
    {
        var (_, _, token) = await TenantAsync();
        var (version, settings) = await CurrentAsync(token);
        settings["hours"] = JsonNode.Parse("""[{"day":"monday","opens":"08:00","closes":"17:00"},{"day":"tuesday","opens":"8am","closes":"17:00"}]""");

        var (status, body) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["hours[1]"], body["errors"]!.AsObject().Select(e => e.Key));
    }

    [Fact]
    public async Task Blank_entries_are_dropped_and_text_trimmed()
    {
        var (tenantId, _, token) = await TenantAsync();
        var (version, settings) = await CurrentAsync(token);
        settings["businessName"] = "  Main Street Plumbing & Heating  ";
        settings["notificationEmails"] = new JsonArray(" owner@example.com ", "", "  ");
        settings["transferNumber"] = "  ";

        var (status, _) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.OK, status);
        var profile = (await Store(tenantId).GetSavedAsync(Ct))!.Profile;
        Assert.Equal("Main Street Plumbing & Heating", profile.BusinessName);
        Assert.Equal(["owner@example.com"], profile.NotificationEmails);
        Assert.Null(profile.TransferNumber);
    }

    // --- business-types task 1.1: "Type cannot be changed" ---

    [Fact]
    public async Task Type_cannot_be_changed()
    {
        var (tenantId, _, token) = await TenantAsync();
        var (version, settings) = await CurrentAsync(token);
        Assert.Equal("home_services", settings["businessType"]!.GetValue<string>());
        settings["businessType"] = "restaurant";
        settings["enabledTrades"] = new JsonArray();

        var (status, body) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["businessType"], body["errors"]!.AsObject().Select(e => e.Key));
        var saved = (await Store(tenantId).GetSavedAsync(Ct))!;
        Assert.Equal((1L, BusinessType.HomeServices), (saved.Version, saved.Profile.BusinessType));
    }

    [Fact]
    public async Task A_restaurant_saves_its_settings_without_trades_and_keeps_its_type()
    {
        var (tenantId, _, token) = await TenantAsync(Profile("Luigi's Pizza") with { EnabledTrades = [], BusinessType = BusinessType.Restaurant });
        var (version, settings) = await CurrentAsync(token);
        settings["greeting"] = "Thanks for calling Luigi's.";
        settings.AsObject().Remove("businessType"); // a page that does not send it keeps the type

        var (status, body) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("restaurant", body["settings"]!["businessType"]!.GetValue<string>());
        Assert.Equal(BusinessType.Restaurant, (await Store(tenantId).GetSavedAsync(Ct))!.Profile.BusinessType);
    }

    // --- phone-ordering task 1.1: ordering settings through the settings API ---

    [Fact]
    public async Task A_restaurant_saves_its_ordering_settings()
    {
        var (tenantId, user, token) = await TenantAsync(Profile("Luigi's Pizza") with { EnabledTrades = [], BusinessType = BusinessType.Restaurant });
        var (version, settings) = await CurrentAsync(token);
        Assert.Null(settings["ordering"]);
        settings["ordering"] = new JsonObject { ["acceptingOrders"] = false, ["taxRateBasisPoints"] = 825, ["prepMinutes"] = 25, ["lastOrderMinutesBeforeClose"] = 20, ["maxItems"] = 40, ["maxTotalCents"] = 40000 };

        var (status, body) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(825, body["settings"]!["ordering"]!["taxRateBasisPoints"]!.GetValue<int>());
        var stored = (await Store(tenantId).GetSavedAsync(Ct))!.Profile.Ordering!;
        Assert.Equal((false, 825, 25), (stored.AcceptingOrders, stored.TaxRateBasisPoints, stored.PrepMinutes));
        Assert.Contains(_logs.Messages, m => m == $"Settings saved for tenant {tenantId} by {user}: version 2, changed ordering");
    }

    // phone-ordering task 5.1: a save that leaves ordering out (an older page, a greeting-only change) keeps it.
    [Fact]
    public async Task A_save_without_ordering_keeps_the_stored_ordering_settings()
    {
        var (tenantId, _, token) = await TenantAsync(Profile("Luigi's Pizza") with
        {
            EnabledTrades = [],
            BusinessType = BusinessType.Restaurant,
            Ordering = new OrderingSettings { TaxRateBasisPoints = 825, PrepMinutes = 30 },
        });
        var (version, settings) = await CurrentAsync(token);
        settings.AsObject().Remove("ordering");
        settings["greeting"] = "Thanks for calling Luigi's, home of the square pie.";

        var (status, _) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.OK, status);
        var stored = (await Store(tenantId).GetSavedAsync(Ct))!.Profile;
        Assert.Equal(("Thanks for calling Luigi's, home of the square pie.", 825, 30), (stored.Greeting, stored.Ordering!.TaxRateBasisPoints, stored.Ordering.PrepMinutes));
    }

    [Fact]
    public async Task Ordering_settings_are_validated_and_refused_for_home_services()
    {
        var (_, _, restaurantToken) = await TenantAsync(Profile("Luigi's Pizza") with { EnabledTrades = [], BusinessType = BusinessType.Restaurant });
        var (rv, restaurant) = await CurrentAsync(restaurantToken);
        restaurant["ordering"] = new JsonObject { ["taxRateBasisPoints"] = 2500 };
        var (_, _, homeToken) = await TenantAsync();
        var (hv, home) = await CurrentAsync(homeToken);
        home["ordering"] = new JsonObject { ["taxRateBasisPoints"] = 825 };

        var (restaurantStatus, restaurantBody) = await PutAsync(restaurantToken, rv, restaurant);
        var (homeStatus, homeBody) = await PutAsync(homeToken, hv, home);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (restaurantStatus, homeStatus));
        Assert.Equal(["ordering.taxRateBasisPoints"], restaurantBody["errors"]!.AsObject().Select(e => e.Key));
        Assert.Equal(["ordering"], homeBody["errors"]!.AsObject().Select(e => e.Key));
    }

    // --- spec: "A save never overwrites a newer change" ---

    [Fact]
    public async Task Someone_else_saved_first()
    {
        var (tenantId, _, firstToken) = await TenantAsync();
        var (_, secondToken) = await MemberAsync(tenantId);
        var (version, firstEdit) = await CurrentAsync(firstToken);
        var (_, secondEdit) = await CurrentAsync(secondToken);
        firstEdit["greeting"] = "First member's greeting.";
        secondEdit["greeting"] = "Second member's greeting.";

        var (firstStatus, _) = await PutAsync(firstToken, version, firstEdit);
        var (secondStatus, conflict) = await PutAsync(secondToken, version, secondEdit);

        Assert.Equal(HttpStatusCode.OK, firstStatus);
        Assert.Equal(HttpStatusCode.Conflict, secondStatus);
        var current = conflict["current"]!;
        Assert.Equal(2, current["version"]!.GetValue<long>());
        Assert.Equal("other", current["updatedBy"]!.GetValue<string>());
        Assert.Equal("First member's greeting.", current["settings"]!["greeting"]!.GetValue<string>());
        Assert.Equal("First member's greeting.", (await Store(tenantId).GetSavedAsync(Ct))!.Profile.Greeting);
    }

    // --- spec: "Changes are logged without their values" ---

    [Fact]
    public async Task Log_line_names_the_fields_and_the_member_but_no_values()
    {
        var (tenantId, user, token) = await TenantAsync();
        var (version, settings) = await CurrentAsync(token);
        var address = $"{Guid.NewGuid():N}@example.com";
        settings["notificationEmails"] = new JsonArray(address);
        settings["transferNumber"] = "+12175550142";

        var (status, _) = await PutAsync(token, version, settings);

        Assert.Equal(HttpStatusCode.OK, status);
        var line = Assert.Single(_logs.Messages, m => m.StartsWith($"Settings saved for tenant {tenantId} ", StringComparison.Ordinal));
        Assert.Equal($"Settings saved for tenant {tenantId} by {user}: version 2, changed notificationEmails, transferNumber", line);
        Assert.DoesNotContain(_logs.Messages, m => m.Contains(address, StringComparison.Ordinal) || m.Contains("2175550142", StringComparison.Ordinal));
    }
}
