using System.Net;
using System.Net.Http.Json;
using DispatchAi.Api.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>tenancy and conversation-history specs: dashboard authentication and membership (design D12).</summary>
public sealed class DashboardAuthTests(WebApplicationFactory<Program> factory, DynamoDbTableFixture table)
    : IClassFixture<WebApplicationFactory<Program>>, IClassFixture<DynamoDbTableFixture>
{
    private readonly DashboardTestHost _host = new(factory, table);

    private HttpClient Client => _host.Client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Token(string? subject, byte[]? key = null, string audience = DashboardTestHost.Audience, DateTime? expires = null) =>
        DashboardTestHost.Token(subject, key, audience, expires);

    private Task AddMemberAsync(string tenantId, string userSub) => _host.Memberships(tenantId).AddMemberAsync(userSub, Ct);

    private async Task<HttpResponseMessage> GetMe(string? token, string query = "", string? tenantHeader = null) =>
        await Client.SendAsync(_host.Get("/api/me" + query, token, tenantHeader), Ct);

    private static string NewId(string prefix) => DashboardTestHost.NewId(prefix);

    // --- 401: no valid token (conversation-history spec "Unauthenticated request") ---

    [Fact]
    public async Task No_token_is_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMe(token: null)).StatusCode);

    [Fact]
    public async Task Token_signed_with_another_key_is_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMe(Token("someone", key: [.. Enumerable.Repeat((byte)9, 32)]))).StatusCode);

    [Fact]
    public async Task Expired_token_is_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await GetMe(Token("someone", expires: DateTime.UtcNow.AddMinutes(-10)))).StatusCode);

    [Fact]
    public async Task Token_for_another_audience_is_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMe(Token("someone", audience: "another-api"))).StatusCode);

    [Fact]
    public async Task Garbage_token_is_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetMe("not.a.jwt")).StatusCode);

    // --- 403: no membership (tenancy spec "User without membership is refused") ---

    [Fact]
    public async Task Valid_token_without_membership_is_403() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await GetMe(Token(NewId("user")))).StatusCode);

    [Fact]
    public async Task Token_without_a_subject_is_403() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await GetMe(Token(subject: null))).StatusCode);

    [Fact]
    public async Task Deactivated_membership_is_403()
    {
        var (user, tenant) = (NewId("user"), NewId("tenant"));
        await AddMemberAsync(tenant, user);
        await _host.Memberships(tenant).DeactivateMemberAsync(user, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await GetMe(Token(user))).StatusCode);
    }

    // --- membership decides the tenant ---

    [Fact]
    public async Task Member_is_scoped_to_their_tenant()
    {
        var (user, tenant) = (NewId("user"), NewId("tenant"));
        await AddMemberAsync(tenant, user);

        using var response = await GetMe(Token(user));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            new DashboardApi.MeResponse(user, tenant, null, null, false, Application.Tenancy.MemberRole.Owner, Domain.Profiles.BusinessType.HomeServices),
            await response.Content.ReadFromJsonAsync<DashboardApi.MeResponse>(ApiJson, Ct));
    }

    /// <summary>As the API writes JSON: enums in snake case ("owner").</summary>
    private static readonly System.Text.Json.JsonSerializerOptions ApiJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.SnakeCaseLower) },
    };

    // --- tenancy spec: "Tenant id in query string is ignored" ---

    [Fact]
    public async Task Tenant_id_in_the_query_string_is_ignored()
    {
        var (user, tenantA, tenantB) = (NewId("user"), NewId("tenant-a"), NewId("tenant-b"));
        await AddMemberAsync(tenantA, user);

        using var response = await GetMe(Token(user), query: $"?tenantId={tenantB}&tenant={tenantB}");

        Assert.Equal(tenantA, (await response.Content.ReadFromJsonAsync<DashboardApi.MeResponse>(ApiJson, Ct))!.TenantId);
    }

    [Fact]
    public async Task Tenant_header_for_a_business_the_user_is_not_a_member_of_is_403()
    {
        var (user, tenantA, tenantB) = (NewId("user"), NewId("tenant-a"), NewId("tenant-b"));
        await AddMemberAsync(tenantA, user);

        Assert.Equal(HttpStatusCode.Forbidden, (await GetMe(Token(user), tenantHeader: tenantB)).StatusCode);
    }

    // --- several memberships ---

    [Fact]
    public async Task User_in_two_businesses_must_choose_one()
    {
        var (user, tenantA, tenantB) = (NewId("user"), NewId("tenant-a"), NewId("tenant-b"));
        await AddMemberAsync(tenantA, user);
        await AddMemberAsync(tenantB, user);

        Assert.Equal(HttpStatusCode.Forbidden, (await GetMe(Token(user))).StatusCode);

        using var chosen = await GetMe(Token(user), tenantHeader: tenantB);
        Assert.Equal(tenantB, (await chosen.Content.ReadFromJsonAsync<DashboardApi.MeResponse>(ApiJson, Ct))!.TenantId);
    }

    [Fact]
    public async Task Health_stays_anonymous() =>
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/health", Ct)).StatusCode);
}
