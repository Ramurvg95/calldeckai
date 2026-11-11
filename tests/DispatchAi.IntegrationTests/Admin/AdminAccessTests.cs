using System.Net;
using System.Text.Json.Nodes;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Admin;

/// <summary>tenant-onboarding task 2.1: spec "Only platform admins can use the admin area".</summary>
public sealed class AdminAccessTests(AdminAccessTests.Host host) : IClassFixture<AdminAccessTests.Host>
{
    private readonly DashboardTestHost _host = host.Dashboard;

    public sealed class Host : IAsyncLifetime
    {
        public WebApplicationFactory<Program> Factory { get; } = new();

        public DynamoDbTableFixture Table { get; } = new();

        public DashboardTestHost Dashboard { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            Dashboard = new DashboardTestHost(Factory, Table);
        }

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
            await Table.DisposeAsync();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DynamoPlatformAdminStore Admins => new(new PlatformTable(_host.Table.Client, _host.Options), TimeProvider.System);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token)
    {
        var request = _host.Get(path, token);
        request.Method = method;
        if (method != HttpMethod.Get && method != HttpMethod.Delete)
        {
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        }

        return await _host.Client.SendAsync(request, Ct);
    }

    /// <summary>Every admin endpoint the app maps, with route values filled in, so endpoints added later are covered too.</summary>
    private IEnumerable<(HttpMethod Method, string Path)> AdminEndpoints() =>
        from endpoint in host.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        let pattern = endpoint.RoutePattern.RawText ?? ""
        where pattern.StartsWith("/api/admin", StringComparison.Ordinal)
        from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []
        select (new HttpMethod(method), Fill(pattern));

    /// <summary>Route values that match their constraints: numbers for <c>:long</c>, a plain id otherwise.</summary>
    private static string Fill(string pattern) =>
        System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(pattern, @"\{[^}:]+:long\}", "1"), @"\{[^}]+\}", "some-id");

    [Fact]
    public async Task A_business_owner_is_refused_on_every_admin_endpoint()
    {
        var tenantId = DashboardTestHost.NewId("tenant");
        var owner = DashboardTestHost.NewId("user");
        await _host.Memberships(tenantId).AddMemberAsync(owner, MemberRole.Owner, null, Ct);
        var endpoints = AdminEndpoints().ToList();
        Assert.NotEmpty(endpoints);

        foreach (var (method, path) in endpoints)
        {
            using var response = await SendAsync(method, path, DashboardTestHost.Token(owner));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task Every_admin_endpoint_needs_a_token()
    {
        foreach (var (method, path) in AdminEndpoints())
        {
            using var response = await SendAsync(method, path, null);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task An_admin_can_list_businesses_and_loses_access_when_revoked()
    {
        var admin = DashboardTestHost.NewId("admin");
        var tenantId = DashboardTestHost.NewId("tenant");
        await new DynamoTenantRegistry(new PlatformTable(_host.Table.Client, _host.Options), TimeProvider.System).UpsertAsync(tenantId, "Listed Plumbing", Ct);
        await Admins.GrantAsync(admin, Ct);

        using var allowed = await SendAsync(HttpMethod.Get, "/api/admin/businesses", DashboardTestHost.Token(admin));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        var listed = JsonNode.Parse(await allowed.Content.ReadAsStringAsync(Ct))!.AsArray();
        Assert.Contains(listed, b => b!["tenantId"]!.GetValue<string>() == tenantId && b["name"]!.GetValue<string>() == "Listed Plumbing");

        Assert.True(await Admins.RevokeAsync(admin, Ct));
        using var refused = await SendAsync(HttpMethod.Get, "/api/admin/businesses", DashboardTestHost.Token(admin));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(await Admins.RevokeAsync(admin, Ct));
    }

    [Fact]
    public async Task The_session_says_whether_the_user_is_a_platform_admin()
    {
        var (admin, other) = (DashboardTestHost.NewId("admin"), DashboardTestHost.NewId("user"));
        await Admins.GrantAsync(admin, Ct);

        async Task<bool> PlatformAdmin(string user)
        {
            using var response = await SendAsync(HttpMethod.Get, "/api/session", DashboardTestHost.Token(user));
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["platformAdmin"]!.GetValue<bool>();
        }

        Assert.True(await PlatformAdmin(admin));
        Assert.False(await PlatformAdmin(other));
    }

    [Fact]
    public async Task Being_an_admin_does_not_make_the_user_a_member_of_any_business()
    {
        var admin = DashboardTestHost.NewId("admin");
        await Admins.GrantAsync(admin, Ct);

        using var me = await SendAsync(HttpMethod.Get, "/api/me", DashboardTestHost.Token(admin));
        using var settings = await SendAsync(HttpMethod.Get, "/api/settings", DashboardTestHost.Token(admin));

        Assert.Equal(HttpStatusCode.Forbidden, me.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
    }
}
