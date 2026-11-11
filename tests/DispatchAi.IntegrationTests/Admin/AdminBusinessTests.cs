using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Admin;

/// <summary>tenant-onboarding task 2.2: creating businesses, their settings and phone number, and the audit lines.</summary>
public sealed class AdminBusinessTests(AdminBusinessTests.Host host) : IClassFixture<AdminBusinessTests.Host>
{
    private readonly DashboardTestHost _host = host.Dashboard;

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

    private PlatformTable Platform => new(_host.Table.Client, _host.Options);

    private DynamoTenantRegistry Registry => new(Platform, TimeProvider.System);

    private async Task<(string Admin, string Token)> AdminAsync()
    {
        var admin = DashboardTestHost.NewId("admin");
        await new DynamoPlatformAdminStore(Platform, TimeProvider.System).GrantAsync(admin, Ct);
        return (admin, DashboardTestHost.Token(admin));
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path, string token, JsonNode? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await _host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private static string NewBusinessId() => $"rapid-{Guid.NewGuid():N}"[..20];

    private static JsonObject Create(string id, string name = "Rapid Plumbing", string timeZone = "America/Chicago", params string[] trades) =>
        new() { ["id"] = id, ["name"] = name, ["timeZone"] = timeZone, ["trades"] = new JsonArray([.. (trades.Length == 0 ? ["plumbing"] : trades).Select(t => (JsonNode)t)]) };

    // --- spec: "A platform admin creates a business" ---

    [Fact]
    public async Task Business_created()
    {
        var (admin, token) = await AdminAsync();
        var id = NewBusinessId();

        var (status, created) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(id));
        var (_, list) = await SendAsync(HttpMethod.Get, "/api/admin/businesses", token);
        var (settingsStatus, settings) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/settings", token);

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal((id, "Rapid Plumbing", 0), (created!["tenantId"]!.GetValue<string>(), created["name"]!.GetValue<string>(), created["owners"]!.GetValue<int>()));
        Assert.Null(created["phoneNumber"]);
        Assert.Contains(list!.AsArray(), b => b!["tenantId"]!.GetValue<string>() == id);
        Assert.Equal(HttpStatusCode.OK, settingsStatus);
        Assert.Equal("Thanks for calling Rapid Plumbing. How can I help?", settings!["settings"]!["greeting"]!.GetValue<string>());
        Assert.Equal(5, settings["settings"]!["hours"]!.AsArray().Count);
        Assert.Equal(admin, (await Registry.GetAsync(id, Ct))!.CreatedBy);
    }

    [Fact]
    public async Task Id_taken()
    {
        var (_, token) = await AdminAsync();
        var id = NewBusinessId();
        await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(id, "First Owner Plumbing"));

        var (status, _) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(id, "Second Plumbing", "America/Denver", "hvac"));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("First Owner Plumbing", (await Registry.GetAsync(id, Ct))!.Name);
        var (_, settings) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/settings", token);
        Assert.Equal("America/Chicago", settings!["settings"]!["timeZone"]!.GetValue<string>());
    }

    [Fact]
    public async Task Invalid_values_are_refused_by_field_and_nothing_is_created()
    {
        var (_, token) = await AdminAsync();

        var (status, problem) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create("Rapid Plumbing!", "", "Mars/Olympus", "roofing"));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["id", "name", "timeZone", "trades"], problem!["errors"]!.AsObject().Select(e => e.Key).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(await Registry.ListAsync(Ct), r => r.TenantId == "Rapid Plumbing!");
    }

    // --- settings through the admin area ---

    [Fact]
    public async Task Settings_saved_by_the_admin_show_as_the_platform_to_members()
    {
        var (admin, token) = await AdminAsync();
        var id = NewBusinessId();
        await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(id));
        var owner = DashboardTestHost.NewId("user");
        await _host.Memberships(id).AddMemberAsync(owner, MemberRole.Owner, null, Ct);
        var (_, view) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/settings", token);
        var settings = view!["settings"]!.DeepClone();
        settings["greeting"] = "Set up by the platform.";

        var (status, saved) = await SendAsync(HttpMethod.Put, $"/api/admin/businesses/{id}/settings", token, new JsonObject { ["version"] = view["version"]!.GetValue<long>(), ["settings"] = settings });
        var (_, seenByOwner) = await SendAsync(HttpMethod.Get, "/api/settings", DashboardTestHost.Token(owner));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("self", saved!["updatedBy"]!.GetValue<string>());
        Assert.Equal("platform", seenByOwner!["updatedBy"]!.GetValue<string>());
        Assert.Equal("Set up by the platform.", seenByOwner["settings"]!["greeting"]!.GetValue<string>());
        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} settings saved for business {id}: changed greeting");
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains("Set up by the platform.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unknown_or_unregistered_business_is_404()
    {
        var (_, token) = await AdminAsync();
        var unregistered = DashboardTestHost.NewId("tenant");
        await _host.Memberships(unregistered).AddMemberAsync(DashboardTestHost.NewId("user"), MemberRole.Owner, null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/admin/businesses/no-such-business/settings", token)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{unregistered}/settings", token)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, "/api/admin/businesses/no-such-business/phone-number", token, new JsonObject { ["e164"] = "+12175550100", ["providerNumberId"] = Guid.NewGuid().ToString() })).Status);
    }

    // --- phone number ---

    [Fact]
    public async Task The_phone_number_routes_calls_to_the_business_and_is_never_logged()
    {
        var (admin, token) = await AdminAsync();
        var (id, other) = (NewBusinessId(), NewBusinessId());
        await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(id));
        await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(other, "Other Plumbing"));
        var providerId = Guid.NewGuid().ToString();
        var number = $"+1217{Random.Shared.Next(1000000, 9999999)}";

        var (status, business) = await SendAsync(HttpMethod.Put, $"/api/admin/businesses/{id}/phone-number", token, new JsonObject { ["e164"] = number, ["providerNumberId"] = providerId });
        var (conflict, _) = await SendAsync(HttpMethod.Put, $"/api/admin/businesses/{other}/phone-number", token, new JsonObject { ["e164"] = number, ["providerNumberId"] = providerId });
        var (invalid, problem) = await SendAsync(HttpMethod.Put, $"/api/admin/businesses/{other}/phone-number", token, new JsonObject { ["e164"] = "555-0100", ["providerNumberId"] = "" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(number, business!["phoneNumber"]!.GetValue<string>());
        var mapping = await new DynamoPhoneNumberStore(Platform, new TenantContext()).FindActiveAsync("vapi", providerId, Ct);
        Assert.Equal(id, mapping!.TenantId);
        Assert.Equal(HttpStatusCode.Conflict, conflict);
        Assert.Equal(HttpStatusCode.BadRequest, invalid);
        Assert.Contains("e164", problem!["errors"]!.AsObject().Select(e => e.Key));
        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} phone number assigned for business {id}");
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains(number[2..], StringComparison.Ordinal));
    }

    [Fact]
    public async Task Creating_a_business_is_audited()
    {
        var (admin, token) = await AdminAsync();
        var id = NewBusinessId();

        await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(id));

        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} business created for business {id}: type home_services");
    }

    // --- business-types task 3.1: restaurants through the API ---

    private static JsonObject Restaurant(string id, params string[] trades) =>
        new() { ["id"] = id, ["name"] = "Luigi's Pizza", ["timeZone"] = "America/Chicago", ["type"] = "restaurant", ["trades"] = new JsonArray([.. trades.Select(t => (JsonNode)t)]) };

    [Fact]
    public async Task Restaurant_created_and_shown_with_its_type_everywhere()
    {
        var (admin, token) = await AdminAsync();
        var id = NewBusinessId();

        var (status, created) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Restaurant(id));
        var owner = DashboardTestHost.NewId("user");
        await _host.Memberships(id).AddMemberAsync(owner, MemberRole.Owner, null, Ct);
        var (_, settings) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/settings", token);
        var (_, me) = await SendAsync(HttpMethod.Get, "/api/me", DashboardTestHost.Token(owner));
        var (_, session) = await SendAsync(HttpMethod.Get, "/api/session", DashboardTestHost.Token(owner));

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("restaurant", created!["type"]!.GetValue<string>());
        Assert.Equal(("restaurant", 0), (settings!["settings"]!["businessType"]!.GetValue<string>(), settings["settings"]!["enabledTrades"]!.AsArray().Count));
        Assert.Equal("restaurant", me!["businessType"]!.GetValue<string>());
        Assert.Equal("restaurant", session!["businesses"]![0]!["businessType"]!.GetValue<string>());
        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} business created for business {id}: type restaurant");
        var (_, list) = await SendAsync(HttpMethod.Get, "/api/admin/businesses", token);
        Assert.Equal("restaurant", list!.AsArray().Single(b => b!["tenantId"]!.GetValue<string>() == id)!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Trades_are_for_home_services_only()
    {
        var (_, token) = await AdminAsync();

        var (restaurantWithTrade, problem) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Restaurant(NewBusinessId(), "plumbing"));
        var homeWithoutTrade = Create(NewBusinessId());
        homeWithoutTrade["trades"] = new JsonArray();
        var (homeStatus, homeProblem) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, homeWithoutTrade);

        Assert.Equal(HttpStatusCode.BadRequest, restaurantWithTrade);
        Assert.Equal("Restaurants have no trades.", problem!["errors"]!["trades"]![0]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, homeStatus);
        Assert.Equal("At least one trade must be enabled.", homeProblem!["errors"]!["trades"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task A_business_created_without_a_type_is_home_services()
    {
        var (_, token) = await AdminAsync();

        var (_, created) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token, Create(NewBusinessId()));

        Assert.Equal("home_services", created!["type"]!.GetValue<string>());
    }
}

