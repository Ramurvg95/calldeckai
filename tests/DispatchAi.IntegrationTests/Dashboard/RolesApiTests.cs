using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>tenant-onboarding task 1.2 (business-team spec): roles over the API, and <c>GET /api/session</c>.</summary>
public sealed class RolesApiTests(RolesApiTests.Host host) : IClassFixture<RolesApiTests.Host>
{
    private readonly DashboardTestHost _host = host.Dashboard;

    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _factory = new();

        public DynamoDbTableFixture Table { get; } = new();

        public DashboardTestHost Dashboard { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            Dashboard = new DashboardTestHost(_factory, Table);
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await Table.DisposeAsync();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DynamoDbTableFixture Table => _host.Table;

    /// <summary>A seeded business (profile and registry) with an owner.</summary>
    private async Task<(string TenantId, string OwnerToken)> BusinessAsync(string name = "Rapid Plumbing")
    {
        var tenantId = DashboardTestHost.NewId("tenant");
        var context = _host.Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(Table.Client, context, _host.Options), new TenantKeys(context), TimeProvider.System)
            .SaveAsync(new BusinessProfile(name, "America/Chicago", [new(DayOfWeek.Monday, new(8, 0), new(17, 0))], "Springfield", ["62701"],
                "Thanks for calling.", "", "", ["plumbing"]), Ct);
        await new DynamoTenantRegistry(new PlatformTable(Table.Client, _host.Options), TimeProvider.System).UpsertAsync(tenantId, name, Ct);
        return (tenantId, await MemberAsync(tenantId, MemberRole.Owner));
    }

    private async Task<string> MemberAsync(string tenantId, MemberRole role, string? user = null)
    {
        user ??= DashboardTestHost.NewId("user");
        await _host.Memberships(tenantId).AddMemberAsync(user, role, null, Ct);
        return DashboardTestHost.Token(user);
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

    // --- spec: "Existing member" ---

    [Fact]
    public async Task A_membership_made_before_roles_is_an_owner_and_gets_its_business_side()
    {
        var (tenantId, _) = await BusinessAsync();
        var user = DashboardTestHost.NewId("user");
        await Table.Client.PutItemAsync(new PutItemRequest
        {
            TableName = Table.TableName,
            Item = new() // the shape the seed wrote before tenant-onboarding
            {
                ["PK"] = new() { S = $"USER#{user}" },
                ["SK"] = new() { S = $"MEMBER#{tenantId}" },
                ["TenantId"] = new() { S = tenantId },
                ["Active"] = new() { BOOL = true },
            },
        }, Ct);

        var (status, me) = await SendAsync(HttpMethod.Get, "/api/me", DashboardTestHost.Token(user));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("owner", me!["role"]!.GetValue<string>());
        Assert.Contains(await _host.Memberships(tenantId).ListMembersAsync(Ct), m => m.UserSub == user && m.Role == MemberRole.Owner);
    }

    [Fact]
    public async Task Me_says_the_role()
    {
        var (tenantId, ownerToken) = await BusinessAsync();
        var staffToken = await MemberAsync(tenantId, MemberRole.Staff);

        Assert.Equal("owner", (await SendAsync(HttpMethod.Get, "/api/me", ownerToken)).Body!["role"]!.GetValue<string>());
        Assert.Equal("staff", (await SendAsync(HttpMethod.Get, "/api/me", staffToken)).Body!["role"]!.GetValue<string>());
    }

    // --- spec: "Staff cannot save settings" ---

    [Fact]
    public async Task Staff_see_the_settings_but_cannot_save_them()
    {
        var (tenantId, _) = await BusinessAsync();
        var staffToken = await MemberAsync(tenantId, MemberRole.Staff);

        var (getStatus, view) = await SendAsync(HttpMethod.Get, "/api/settings", staffToken);
        var settings = view!["settings"]!.DeepClone();
        settings["greeting"] = "Changed by staff.";
        var (putStatus, problem) = await SendAsync(HttpMethod.Put, "/api/settings", staffToken, new JsonObject { ["version"] = view["version"]!.GetValue<long>(), ["settings"] = settings });

        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, putStatus);
        Assert.Equal("Only an owner of this business can do this.", problem!["title"]!.GetValue<string>());
        var (_, after) = await SendAsync(HttpMethod.Get, "/api/settings", staffToken);
        Assert.Equal(("Thanks for calling.", 1L), (after!["settings"]!["greeting"]!.GetValue<string>(), after["version"]!.GetValue<long>()));
    }

    [Fact]
    public async Task An_owner_can_save_the_settings()
    {
        var (_, ownerToken) = await BusinessAsync();
        var (_, view) = await SendAsync(HttpMethod.Get, "/api/settings", ownerToken);
        var settings = view!["settings"]!.DeepClone();
        settings["greeting"] = "Changed by the owner.";

        var (status, _) = await SendAsync(HttpMethod.Put, "/api/settings", ownerToken, new JsonObject { ["version"] = view["version"]!.GetValue<long>(), ["settings"] = settings });

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Theory]
    [InlineData("POST", "/api/calendar/connect")]
    [InlineData("PUT", "/api/calendar")]
    [InlineData("DELETE", "/api/calendar")]
    public async Task Staff_cannot_change_the_calendar(string method, string path)
    {
        var (tenantId, _) = await BusinessAsync();
        var staffToken = await MemberAsync(tenantId, MemberRole.Staff);

        var (status, _) = await SendAsync(new HttpMethod(method), path, staffToken, method == "PUT" ? new JsonObject { ["calendarId"] = "x" } : null);
        var (viewStatus, _) = await SendAsync(HttpMethod.Get, "/api/calendar", staffToken);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(HttpStatusCode.OK, viewStatus);
    }

    // --- GET /api/session (design O2) ---

    [Fact]
    public async Task The_session_lists_only_the_users_businesses_with_names_and_roles()
    {
        var (tenantA, _) = await BusinessAsync("Rapid Plumbing");
        var (tenantB, _) = await BusinessAsync("Bright Electric");
        await BusinessAsync("Someone Else's Heating");
        var user = DashboardTestHost.NewId("user");
        await MemberAsync(tenantA, MemberRole.Staff, user);
        var token = await MemberAsync(tenantB, MemberRole.Owner, user);

        var (status, session) = await SendAsync(HttpMethod.Get, "/api/session", token);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(user, session!["userId"]!.GetValue<string>());
        Assert.Equal(
            $$"""[{"tenantId":"{{tenantB}}","name":"Bright Electric","role":"owner","businessType":"home_services"},{"tenantId":"{{tenantA}}","name":"Rapid Plumbing","role":"staff","businessType":"home_services"}]""",
            session["businesses"]!.ToJsonString());
    }

    [Fact]
    public async Task A_person_who_has_not_joined_gets_an_empty_session_not_403()
    {
        var (status, session) = await SendAsync(HttpMethod.Get, "/api/session", DashboardTestHost.Token(DashboardTestHost.NewId("user")));
        var (meStatus, _) = await SendAsync(HttpMethod.Get, "/api/me", DashboardTestHost.Token(DashboardTestHost.NewId("user")));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("[]", session!["businesses"]!.ToJsonString());
        Assert.Equal(HttpStatusCode.Forbidden, meStatus);
    }

    [Fact]
    public async Task The_session_needs_a_valid_token()
    {
        using var response = await _host.Client.SendAsync(_host.Get("/api/session", null), Ct);
        using var badKey = await _host.Client.SendAsync(_host.Get("/api/session", DashboardTestHost.Token("someone", key: new byte[32])), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, badKey.StatusCode);
    }
}
