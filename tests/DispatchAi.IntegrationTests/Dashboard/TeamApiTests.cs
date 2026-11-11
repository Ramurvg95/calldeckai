using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Dashboard;

/// <summary>tenant-onboarding task 4.1: business-team spec "Owners manage the team".</summary>
public sealed class TeamApiTests(TeamApiTests.Host host) : IClassFixture<TeamApiTests.Host>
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

    /// <summary>A registered business with these members (user id → role).</summary>
    private async Task<string> BusinessAsync(params (string User, MemberRole Role)[] members)
    {
        var tenantId = DashboardTestHost.NewId("tenant");
        await new DynamoTenantRegistry(new PlatformTable(_host.Table.Client, _host.Options), TimeProvider.System).UpsertAsync(tenantId, "Rapid Plumbing", Ct);
        foreach (var (user, role) in members)
        {
            await _host.Memberships(tenantId).AddMemberAsync(user, role, $"{user}@rapid.example", Ct);
        }

        return tenantId;
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path, string user)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DashboardTestHost.Token(user));
        using var response = await _host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private static string NewUser() => DashboardTestHost.NewId("user");

    [Fact]
    public async Task The_team_lists_members_with_roles_and_marks_you()
    {
        var (owner, staff) = (NewUser(), NewUser());
        await BusinessAsync((owner, MemberRole.Owner), (staff, MemberRole.Staff));

        var (status, team) = await SendAsync(HttpMethod.Get, "/api/team", staff);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(
            [(owner, "owner", false), (staff, "staff", true)],
            team!["members"]!.AsArray().Select(m => (m!["userId"]!.GetValue<string>(), m["role"]!.GetValue<string>(), m["you"]!.GetValue<bool>())));
    }

    [Fact]
    public async Task Member_removed()
    {
        var (owner, staff) = (NewUser(), NewUser());
        var tenantId = await BusinessAsync((owner, MemberRole.Owner), (staff, MemberRole.Staff));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/me", staff)).Status);

        var (status, _) = await SendAsync(HttpMethod.Delete, $"/api/team/members/{staff}", owner);

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/me", staff)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/conversations", staff)).Status);
        var (_, team) = await SendAsync(HttpMethod.Get, "/api/team", owner);
        Assert.Equal([owner], team!["members"]!.AsArray().Select(m => m!["userId"]!.GetValue<string>()));
        Assert.Contains(host.Logs.Messages, m => m == $"Member {staff} removed from business {tenantId} by {owner}");
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains($"{staff}@rapid.example", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Last_owner_kept()
    {
        var owner = NewUser();
        await BusinessAsync((owner, MemberRole.Owner));

        var (status, problem) = await SendAsync(HttpMethod.Delete, $"/api/team/members/{owner}", owner);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("A business needs at least one owner. Make someone else an owner first.", problem!["title"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/me", owner)).Status);
    }

    [Fact]
    public async Task Two_owners_removing_each_other_at_once_leave_one()
    {
        var (first, second) = (NewUser(), NewUser());
        await BusinessAsync((first, MemberRole.Owner), (second, MemberRole.Owner));

        var results = await Task.WhenAll(
            SendAsync(HttpMethod.Delete, $"/api/team/members/{second}", first),
            SendAsync(HttpMethod.Delete, $"/api/team/members/{first}", second));

        // Either one removal wins and the other is refused (last owner, or the remover was just removed), or both are
        // refused: never zero owners.
        var stillOwners = 0;
        foreach (var user in new[] { first, second })
        {
            stillOwners += (await SendAsync(HttpMethod.Get, "/api/me", user)).Status == HttpStatusCode.OK ? 1 : 0;
        }

        Assert.True(stillOwners >= 1, $"Results: {string.Join(", ", results.Select(r => r.Status))}");
        Assert.Contains(results, r => r.Status != HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task An_owner_may_leave_when_another_owner_remains()
    {
        var (first, second) = (NewUser(), NewUser());
        await BusinessAsync((first, MemberRole.Owner), (second, MemberRole.Owner));

        var (status, _) = await SendAsync(HttpMethod.Delete, $"/api/team/members/{first}", first);

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/me", first)).Status);
    }

    [Fact]
    public async Task Staff_cannot_remove_anyone()
    {
        var (owner, staff, other) = (NewUser(), NewUser(), NewUser());
        await BusinessAsync((owner, MemberRole.Owner), (staff, MemberRole.Staff), (other, MemberRole.Staff));

        var (status, _) = await SendAsync(HttpMethod.Delete, $"/api/team/members/{other}", staff);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/me", other)).Status);
    }

    [Fact]
    public async Task Members_of_another_business_are_never_listed_or_removable()
    {
        var (ownerA, ownerB, staffB) = (NewUser(), NewUser(), NewUser());
        await BusinessAsync((ownerA, MemberRole.Owner));
        await BusinessAsync((ownerB, MemberRole.Owner), (staffB, MemberRole.Staff));

        var (_, team) = await SendAsync(HttpMethod.Get, "/api/team", ownerA);
        var (remove, _) = await SendAsync(HttpMethod.Delete, $"/api/team/members/{staffB}", ownerA);

        Assert.Equal([ownerA], team!["members"]!.AsArray().Select(m => m!["userId"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, remove);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/me", staffB)).Status);
    }

    [Fact]
    public async Task Removing_an_unknown_or_malformed_user_is_404()
    {
        var owner = NewUser();
        await BusinessAsync((owner, MemberRole.Owner));

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, $"/api/team/members/{NewUser()}", owner)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, "/api/team/members/a%23b", owner)).Status);
    }
}
