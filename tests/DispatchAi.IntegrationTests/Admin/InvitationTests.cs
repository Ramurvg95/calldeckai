using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using DispatchAi.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DispatchAi.IntegrationTests.Admin;

/// <summary>tenant-onboarding tasks 3.1 and 3.2: invitations, from sending to joining.</summary>
public sealed class InvitationTests(InvitationTests.Host host) : IClassFixture<InvitationTests.Host>, IDisposable
{
    private readonly DashboardTestHost _host = host.Dashboard;

    /// <summary>A clock the tests can move, for expiry. Shared by the class: each test puts it back.</summary>
    public sealed class AdjustableTime : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
    }

    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _factory = new();

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public AdjustableTime Time { get; } = new();

        public DashboardTestHost Dashboard { get; private set; } = null!;

        /// <summary>The same app, refusing tokens without a verified email (as outside Development).</summary>
        public DashboardTestHost Strict { get; private set; } = null!;

        public FakeEmailSender Email => Dashboard.Services.GetRequiredService<FakeEmailSender>();

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            Dashboard = new DashboardTestHost(_factory, Table, Logs, Configure(allowUnverified: true));
            Strict = new DashboardTestHost(_factory, Table, Logs, Configure(allowUnverified: false));
        }

        private Action<IWebHostBuilder> Configure(bool allowUnverified) => web =>
        {
            web.UseSetting("Notifications:Sender", FakeEmailSender.SenderName);
            web.UseSetting("Notifications:DashboardBaseUrl", "https://app.example");
            web.UseSetting("Invitations:AllowUnverifiedEmail", allowUnverified ? "true" : "false");
            web.ConfigureServices(services => services.AddSingleton<TimeProvider>(Time));
        };

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await Table.DisposeAsync();
        }
    }

    public void Dispose()
    {
        host.Time.Offset = TimeSpan.Zero;
        host.Email.Reset();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PlatformTable Platform => new(_host.Table.Client, _host.Options);

    private async Task<(string Admin, string Token)> AdminAsync()
    {
        var admin = DashboardTestHost.NewId("admin");
        await new DynamoPlatformAdminStore(Platform, TimeProvider.System).GrantAsync(admin, Ct);
        return (admin, DashboardTestHost.Token(admin));
    }

    /// <summary>A business created through the admin area.</summary>
    private async Task<(string Id, string AdminToken, string Admin)> BusinessAsync(string name = "Rapid Plumbing")
    {
        var (admin, token) = await AdminAsync();
        var id = $"biz-{Guid.NewGuid():N}"[..20];
        var (status, _) = await SendAsync(HttpMethod.Post, "/api/admin/businesses", token,
            new JsonObject { ["id"] = id, ["name"] = name, ["timeZone"] = "America/Chicago", ["trades"] = new JsonArray("plumbing") });
        Assert.Equal(HttpStatusCode.Created, status);
        return (id, token, admin);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path, string token, JsonNode? body = null, DashboardTestHost? via = null, string? tenantHeader = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (tenantHeader is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenantHeader);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await (via ?? _host).Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private async Task<(string Link, string Code, JsonNode Invitation)> InviteAsync(string businessId, string adminToken, string email, string role = "owner")
    {
        var (status, sent) = await SendAsync(HttpMethod.Post, $"/api/admin/businesses/{businessId}/invitations", adminToken, new JsonObject { ["email"] = email, ["role"] = role });
        Assert.Equal(HttpStatusCode.Created, status);
        var link = sent!["link"]!.GetValue<string>();
        return (link, link[(link.IndexOf("code=", StringComparison.Ordinal) + 5)..], sent["invitation"]!);
    }

    private Task<(HttpStatusCode Status, JsonNode? Body)> AcceptAsync(string code, string token, DashboardTestHost? via = null) =>
        SendAsync(HttpMethod.Post, "/api/invitations/accept", token, new JsonObject { ["code"] = code }, via);

    private static string NewEmail() => $"owner-{Guid.NewGuid():N}@rapid.example";

    private static string NewUser() => DashboardTestHost.NewId("user");

    // ========== task 3.1: sending ==========

    [Fact]
    public async Task Invitation_sent()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var email = NewEmail();
        var before = DateTimeOffset.UtcNow;

        var (link, code, invitation) = await InviteAsync(id, adminToken, email);

        Assert.StartsWith("https://app.example/join?code=", link, StringComparison.Ordinal);
        Assert.Equal(43, code.Length);
        var message = Assert.Single(host.Email.Sent);
        Assert.Equal([email], message.To);
        Assert.Equal("You're invited to join Rapid Plumbing on Dispatch AI", message.Subject);
        Assert.Contains(link, message.Body, StringComparison.Ordinal);
        Assert.Contains("as an owner", message.Body, StringComparison.Ordinal);
        Assert.True(invitation["emailSent"]!.GetValue<bool>());

        var (_, team) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/team", adminToken);
        var listed = Assert.Single(team!["invitations"]!.AsArray())!;
        Assert.Equal((email, "owner", "pending"), (listed["email"]!.GetValue<string>(), listed["role"]!.GetValue<string>(), listed["status"]!.GetValue<string>()));
        var expires = listed["expiresAtUtc"]!.GetValue<DateTimeOffset>();
        Assert.InRange(expires - before, TimeSpan.FromDays(7) - TimeSpan.FromSeconds(5), TimeSpan.FromDays(7) + TimeSpan.FromSeconds(5));
        Assert.Null(listed["code"]);
        Assert.DoesNotContain(code, team.ToJsonString(), StringComparison.Ordinal);

        // Only the code's hash is stored: no attribute of any item holds the code itself.
        var scan = await _host.Table.Client.ScanAsync(new Amazon.DynamoDBv2.Model.ScanRequest { TableName = _host.Table.TableName }, Ct);
        Assert.DoesNotContain(scan.Items.SelectMany(i => i.Values), v => v.S?.Contains(code, StringComparison.Ordinal) == true);
        Assert.Contains(scan.Items, i => i["PK"].S == "INVITE#" + InvitationService.Hash(code));
    }

    [Fact]
    public async Task Resent_invitation()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, oldCode, invitation) = await InviteAsync(id, adminToken, NewEmail());
        var inviteId = invitation["inviteId"]!.GetValue<string>();

        var (status, resent) = await SendAsync(HttpMethod.Post, $"/api/admin/businesses/{id}/invitations/{inviteId}/resend", adminToken);
        var newLink = resent!["link"]!.GetValue<string>();
        var newCode = newLink[(newLink.IndexOf("code=", StringComparison.Ordinal) + 5)..];

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEqual(oldCode, newCode);
        Assert.Equal(2, host.Email.Sent.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={oldCode}", DashboardTestHost.Token(NewUser()))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={newCode}", DashboardTestHost.Token(NewUser()))).Status);
    }

    [Fact]
    public async Task A_revoked_invitation_stops_working()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, invitation) = await InviteAsync(id, adminToken, NewEmail());
        var inviteId = invitation["inviteId"]!.GetValue<string>();

        var (status, _) = await SendAsync(HttpMethod.Delete, $"/api/admin/businesses/{id}/invitations/{inviteId}", adminToken);
        var (again, _) = await SendAsync(HttpMethod.Delete, $"/api/admin/businesses/{id}/invitations/{inviteId}", adminToken);
        var (accept, problem) = await AcceptAsync(code, DashboardTestHost.Token(NewUser()));
        var (preview, _) = await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={code}", DashboardTestHost.Token(NewUser()));

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(HttpStatusCode.BadRequest, preview);
        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Equal(HttpStatusCode.BadRequest, accept);
        Assert.Equal(Api.Dashboard.InvitationsApi.NotUsableMessage, problem!["title"]!.GetValue<string>());
        var (_, team) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/team", adminToken);
        Assert.Equal("revoked", team!["invitations"]![0]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_address_with_a_pending_invitation_is_not_invited_twice_and_bad_addresses_are_refused()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var email = NewEmail();
        await InviteAsync(id, adminToken, email);

        var (twice, _) = await SendAsync(HttpMethod.Post, $"/api/admin/businesses/{id}/invitations", adminToken, new JsonObject { ["email"] = email.ToUpperInvariant() });
        var (invalid, problem) = await SendAsync(HttpMethod.Post, $"/api/admin/businesses/{id}/invitations", adminToken, new JsonObject { ["email"] = "owner(at)example" });

        Assert.Equal(HttpStatusCode.Conflict, twice);
        Assert.Equal(HttpStatusCode.BadRequest, invalid);
        Assert.Equal(["email"], problem!["errors"]!.AsObject().Select(e => e.Key));
        Assert.Single(host.Email.Sent);
    }

    [Fact]
    public async Task An_owner_invites_staff_to_their_own_business_only()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (other, _, _) = await BusinessAsync("Other Plumbing");
        var (_, ownerCode, _) = await InviteAsync(id, adminToken, NewEmail());
        var owner = NewUser();
        await AcceptAsync(ownerCode, DashboardTestHost.Token(owner));
        var staffEmail = $"tech-{Guid.NewGuid():N}@rapid.example";

        var (status, sent) = await SendAsync(HttpMethod.Post, "/api/team/invitations", DashboardTestHost.Token(owner), new JsonObject { ["email"] = staffEmail, ["role"] = "staff" });
        var (otherBusiness, _) = await SendAsync(HttpMethod.Post, "/api/team/invitations", DashboardTestHost.Token(owner), new JsonObject { ["email"] = NewEmail() }, tenantHeader: other);

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("staff", sent!["invitation"]!["role"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden, otherBusiness);
        var (_, otherTeam) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{other}/team", adminToken);
        Assert.Empty(otherTeam!["invitations"]!.AsArray());
        var (_, ownTeam) = await SendAsync(HttpMethod.Get, "/api/team", DashboardTestHost.Token(owner));
        Assert.Contains(ownTeam!["invitations"]!.AsArray(), i => i!["email"]!.GetValue<string>() == staffEmail);
    }

    [Fact]
    public async Task Staff_cannot_invite()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, _) = await InviteAsync(id, adminToken, NewEmail(), role: "staff");
        var staff = NewUser();
        await AcceptAsync(code, DashboardTestHost.Token(staff));

        var (status, _) = await SendAsync(HttpMethod.Post, "/api/team/invitations", DashboardTestHost.Token(staff), new JsonObject { ["email"] = NewEmail() });
        var (view, _) = await SendAsync(HttpMethod.Get, "/api/team", DashboardTestHost.Token(staff));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(HttpStatusCode.OK, view);
    }

    [Fact]
    public async Task A_send_failure_is_shown_and_the_link_is_still_given_once()
    {
        var (id, adminToken, _) = await BusinessAsync();
        host.Email.Failing = EmailFailure.Unavailable;

        var (link, code, invitation) = await InviteAsync(id, adminToken, NewEmail());

        Assert.False(invitation["emailSent"]!.GetValue<bool>());
        Assert.Contains("/join?code=", link, StringComparison.Ordinal);
        var (_, team) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/team", adminToken);
        Assert.False(team!["invitations"]![0]!["emailSent"]!.GetValue<bool>());
        Assert.Contains(host.Logs.Messages, m => m.StartsWith($"Invitation email not sent for business {id}", StringComparison.Ordinal) && m.EndsWith("Unavailable", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={code}", DashboardTestHost.Token(NewUser()))).Status);
    }

    [Fact]
    public async Task Audit_line()
    {
        var (id, adminToken, admin) = await BusinessAsync();
        var email = NewEmail();

        var (_, code, _) = await InviteAsync(id, adminToken, email);

        Assert.Contains(host.Logs.Messages, m => m == $"Admin {admin} invite created for business {id}: role owner");
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains(email, StringComparison.OrdinalIgnoreCase) || m.Contains(code, StringComparison.Ordinal));
    }

    // ========== task 3.2: joining ==========

    [Fact]
    public async Task Owner_joins_and_sees_only_that_business()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (other, _, _) = await BusinessAsync("Someone Else's Heating");
        var email = NewEmail();
        var (_, code, _) = await InviteAsync(id, adminToken, email);
        var user = NewUser();
        var token = DashboardTestHost.Token(user);

        var (preview, shown) = await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={code}", token);
        var (status, accepted) = await AcceptAsync(code, token);

        Assert.Equal(HttpStatusCode.OK, preview);
        Assert.Equal(("Rapid Plumbing", "owner"), (shown!["businessName"]!.GetValue<string>(), shown["role"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(id, accepted!["tenantId"]!.GetValue<string>());
        var (_, me) = await SendAsync(HttpMethod.Get, "/api/me", token);
        Assert.Equal((id, "owner"), (me!["tenantId"]!.GetValue<string>(), me["role"]!.GetValue<string>()));
        var (_, session) = await SendAsync(HttpMethod.Get, "/api/session", token);
        Assert.Equal([id], session!["businesses"]!.AsArray().Select(b => b!["tenantId"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/settings", token, tenantHeader: other)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/team", token, tenantHeader: other)).Status);
        var (_, team) = await SendAsync(HttpMethod.Get, "/api/team", token);
        var member = Assert.Single(team!["members"]!.AsArray())!;
        Assert.Equal((user, email, true), (member["userId"]!.GetValue<string>(), member["email"]!.GetValue<string>(), member["you"]!.GetValue<bool>()));
        Assert.Equal("accepted", team["invitations"]![0]!["status"]!.GetValue<string>());
        Assert.Equal(1, (await new DynamoTenantRegistry(Platform, TimeProvider.System).GetAsync(id, Ct))!.OwnerCount);
    }

    [Fact]
    public async Task Used_link()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, _) = await InviteAsync(id, adminToken, NewEmail());
        await AcceptAsync(code, DashboardTestHost.Token(NewUser()));
        var second = NewUser();

        var (status, problem) = await AcceptAsync(code, DashboardTestHost.Token(second));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(Api.Dashboard.InvitationsApi.NotUsableMessage, problem!["title"]!.GetValue<string>());
        Assert.Empty(await _host.Memberships(id).ListActiveTenantIdsAsync(second, Ct));
    }

    [Fact]
    public async Task Expired_link()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, _) = await InviteAsync(id, adminToken, NewEmail());
        host.Time.Offset = TimeSpan.FromDays(8);
        var user = NewUser();

        var (preview, _) = await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={code}", DashboardTestHost.Token(user));
        var (status, problem) = await AcceptAsync(code, DashboardTestHost.Token(user));

        Assert.Equal(HttpStatusCode.BadRequest, preview);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(Api.Dashboard.InvitationsApi.NotUsableMessage, problem!["title"]!.GetValue<string>());
        Assert.Empty(await _host.Memberships(id).ListActiveTenantIdsAsync(user, Ct));
        var (_, team) = await SendAsync(HttpMethod.Get, $"/api/admin/businesses/{id}/team", adminToken);
        Assert.Equal("expired", team!["invitations"]![0]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Expiry_is_checked_by_the_store_too()
    {
        // The service checks expiry before accepting; the store's condition is the second line, for a link that expires
        // between the check and the write.
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, _) = await InviteAsync(id, adminToken, NewEmail());
        var store = _host.Services.CreateScope().ServiceProvider;
        store.GetRequiredService<ITenantContext>().Set(id);
        var invitations = store.GetRequiredService<IInvitationStore>();
        var hash = InvitationService.Hash(code);
        var lookup = (await invitations.FindAsync(hash, Ct))!;

        await Assert.ThrowsAsync<InvitationNotUsableException>(() =>
            invitations.AcceptAsync(hash, lookup, NewUser(), MemberRole.Owner, lookup.ExpiresAtUtc.AddSeconds(1), Ct));
    }

    [Fact]
    public async Task Wrong_account()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var email = NewEmail();
        var (_, code, _) = await InviteAsync(id, adminToken, email);
        var wrong = NewUser();

        var (status, problem) = await AcceptAsync(code, DashboardTestHost.Token(wrong, email: "someone@else.example", emailVerified: true));
        var right = NewUser();
        var (ok, _) = await AcceptAsync(code, DashboardTestHost.Token(right, email: email.ToUpperInvariant(), emailVerified: true));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("This invitation is for another address. Sign in with o***@rapid.example to accept it.", problem!["title"]!.GetValue<string>());
        Assert.Empty(await _host.Memberships(id).ListActiveTenantIdsAsync(wrong, Ct));
        Assert.Equal(HttpStatusCode.OK, ok);
    }

    [Fact]
    public async Task Without_a_verified_email_accepting_needs_the_development_setting()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, _) = await InviteAsync(id, adminToken, NewEmail());
        var user = NewUser();

        var (refused, problem) = await AcceptAsync(code, DashboardTestHost.Token(user), via: host.Strict);
        var (unverified, _) = await AcceptAsync(code, DashboardTestHost.Token(user, email: "x@rapid.example", emailVerified: false), via: host.Strict);
        var (allowed, _) = await AcceptAsync(code, DashboardTestHost.Token(user));

        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.StartsWith("This invitation is for another address.", problem!["title"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, unverified);
        Assert.Equal(HttpStatusCode.OK, allowed);
    }

    [Fact]
    public void The_development_setting_is_refused_outside_development()
    {
        var production = new TestEnvironment(Environments.Production);
        var development = new TestEnvironment(Environments.Development);

        var ex = Assert.Throws<InvalidOperationException>(() => Api.DispatchAiApp.CheckInvitationOptions(production, new InvitationOptions { AllowUnverifiedEmail = true }));
        Api.DispatchAiApp.CheckInvitationOptions(production, new InvitationOptions());
        Api.DispatchAiApp.CheckInvitationOptions(development, new InvitationOptions { AllowUnverifiedEmail = true });

        Assert.Contains("Development only", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_people_accepting_at_once_one_succeeds()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, code, _) = await InviteAsync(id, adminToken, NewEmail());
        var users = Enumerable.Range(0, 4).Select(_ => NewUser()).ToList();

        var results = await Task.WhenAll(users.Select(u => AcceptAsync(code, DashboardTestHost.Token(u))));

        Assert.Single(results, r => r.Status == HttpStatusCode.OK);
        Assert.Single(await _host.Memberships(id).ListMembersAsync(Ct));
        Assert.Equal(1, (await new DynamoTenantRegistry(Platform, TimeProvider.System).GetAsync(id, Ct))!.OwnerCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-code")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")] // the right shape, but no such invitation
    [InlineData("../../INVITE#x")]
    public async Task Every_unusable_code_gets_the_same_answer(string code)
    {
        var (status, problem) = await AcceptAsync(code, DashboardTestHost.Token(NewUser()));
        var (preview, previewProblem) = await SendAsync(HttpMethod.Get, $"/api/invitations/preview?code={Uri.EscapeDataString(code)}", DashboardTestHost.Token(NewUser()));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (status, preview));
        Assert.Equal(Api.Dashboard.InvitationsApi.NotUsableMessage, problem!["title"]!.GetValue<string>());
        Assert.Equal(Api.Dashboard.InvitationsApi.NotUsableMessage, previewProblem!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_owner_accepting_a_staff_invitation_stays_an_owner()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var (_, ownerCode, _) = await InviteAsync(id, adminToken, NewEmail());
        var user = NewUser();
        await AcceptAsync(ownerCode, DashboardTestHost.Token(user));
        var (_, staffCode, _) = await InviteAsync(id, adminToken, NewEmail(), role: "staff");

        var (status, _) = await AcceptAsync(staffCode, DashboardTestHost.Token(user));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([new Membership(id, MemberRole.Owner)], await _host.Memberships(id).ListActiveMembershipsAsync(user, Ct));
    }

    [Fact]
    public async Task Too_many_attempts_are_refused()
    {
        var token = DashboardTestHost.Token(NewUser());
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= Api.Dashboard.InvitationsApi.RequestsPerMinute; i++)
        {
            statuses.Add((await SendAsync(HttpMethod.Get, "/api/invitations/preview?code=x", token)).Status);
        }

        Assert.All(statuses.Take(Api.Dashboard.InvitationsApi.RequestsPerMinute), s => Assert.Equal(HttpStatusCode.BadRequest, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/invitations/preview?code=x", DashboardTestHost.Token(NewUser()))).Status);
    }

    [Fact]
    public async Task Joining_is_logged_without_codes_or_addresses()
    {
        var (id, adminToken, _) = await BusinessAsync();
        var email = NewEmail();
        var (_, code, invitation) = await InviteAsync(id, adminToken, email);
        var user = NewUser();

        await AcceptAsync(code, DashboardTestHost.Token(user));

        Assert.Contains(host.Logs.Messages, m => m == $"Invitation accepted for business {id}: invitation {invitation["inviteId"]!.GetValue<string>()}, role owner, by {user}");
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains(email, StringComparison.OrdinalIgnoreCase) || m.Contains(code, StringComparison.Ordinal));
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "DispatchAi.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
