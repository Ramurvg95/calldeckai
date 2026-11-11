using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DispatchAi.Api.Dashboard;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Calendar;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Tenancy;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Calendar;

/// <summary>
/// Calendar tasks 4.2–4.3: the connection flow and the calendar API through the real API, with the fake provider's
/// consent (its "consent page" is our own callback), on DynamoDB Local (calendar-integration spec).
/// </summary>
public sealed class CalendarApiTests(CalendarApiTests.Host host) : IClassFixture<CalendarApiTests.Host>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(string TenantId, string Token)> MemberAsync()
    {
        var (tenantId, user) = (DashboardTestHost.NewId("tenant"), DashboardTestHost.NewId("user"));
        var context = new TenantContext();
        context.Set(tenantId);
        await new DynamoMembershipStore(new PlatformTable(host.Table.Client, host.Options), context, TimeProvider.System).AddMemberAsync(user, Ct);
        return (tenantId, DashboardTestHost.Token(user));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private async Task<JsonElement> StatusAsync(string token)
    {
        using var response = await SendAsync(HttpMethod.Get, CalendarApi.Path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    /// <summary>Starts a connection and returns the consent URL's query (state and the fake's code).</summary>
    private async Task<(string State, string Code)> StartAsync(string token)
    {
        using var response = await SendAsync(HttpMethod.Post, CalendarApi.Path + "/connect", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var url = new Uri(JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("authorizationUrl").GetString()!);
        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        return (query["state"]!, query["code"]!);
    }

    private async Task<string> CallbackAsync(string query)
    {
        using var response = await host.Client.GetAsync(CalendarApi.CallbackPath + "?" + query, Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    // --- spec: "Calendar connected" ---

    [Fact]
    public async Task A_member_connects_the_calendar_through_the_consent_flow()
    {
        var (_, token) = await MemberAsync();
        Assert.False((await StatusAsync(token)).GetProperty("connected").GetBoolean());

        var (state, code) = await StartAsync(token);
        var landing = await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}");

        Assert.Equal("/calendar?result=connected", landing);
        var status = await StatusAsync(token);
        Assert.True(status.GetProperty("connected").GetBoolean());
        Assert.Equal(("fake", "primary", "Fake business calendar", "connected"),
            (status.GetProperty("provider").GetString(), status.GetProperty("calendarId").GetString(), status.GetProperty("calendarName").GetString(), status.GetProperty("status").GetString()));
    }

    // --- spec: "Consent completed for the wrong business is rejected" ---

    [Theory]
    [InlineData("never-issued")]
    [InlineData("")]
    public async Task A_state_that_was_never_issued_connects_nothing(string state)
    {
        Assert.Equal("/calendar?result=expired", await CallbackAsync($"code={FakeCalendarAuthorization.Code}&state={state}"));
    }

    [Fact]
    public async Task A_used_state_works_only_once()
    {
        var (_, token) = await MemberAsync();
        var (state, code) = await StartAsync(token);
        await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}");
        await SendAsync(HttpMethod.Delete, CalendarApi.Path, token);

        Assert.Equal("/calendar?result=expired", await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}"));
        Assert.False((await StatusAsync(token)).GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task An_expired_state_connects_nothing()
    {
        var (tenantId, token) = await MemberAsync();
        var state = "expired-" + Guid.NewGuid().ToString("N");
        using (var scope = host.App.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICalendarConsentStore>().SaveAsync(
                new CalendarConsent(state, tenantId, "user", "fake", "verifier", DateTimeOffset.UtcNow.AddSeconds(-1)), Ct);
        }

        Assert.Equal("/calendar?result=expired", await CallbackAsync($"code={FakeCalendarAuthorization.Code}&state={state}"));
        Assert.False((await StatusAsync(token)).GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task The_consent_connects_only_the_business_that_started_it_whatever_the_redirect_says()
    {
        var (_, tokenA) = await MemberAsync();
        var (tenantB, tokenB) = await MemberAsync();
        var (state, code) = await StartAsync(tokenA);

        await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}&tenantId={tenantB}&tenant={tenantB}");

        Assert.True((await StatusAsync(tokenA)).GetProperty("connected").GetBoolean());
        Assert.False((await StatusAsync(tokenB)).GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task A_declined_consent_connects_nothing()
    {
        var (_, token) = await MemberAsync();
        var (state, _) = await StartAsync(token);

        Assert.Equal("/calendar?result=declined", await CallbackAsync($"error=access_denied&state={Uri.EscapeDataString(state)}"));
        Assert.False((await StatusAsync(token)).GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task A_code_the_provider_refuses_connects_nothing()
    {
        var (_, token) = await MemberAsync();
        var (state, _) = await StartAsync(token);

        Assert.Equal("/calendar?result=failed", await CallbackAsync($"code=wrong-code&state={Uri.EscapeDataString(state)}"));
        Assert.False((await StatusAsync(token)).GetProperty("connected").GetBoolean());
    }

    // --- task 4.3: status, choice, disconnect ---

    [Fact]
    public async Task The_status_never_contains_a_token()
    {
        var (tenantId, token) = await MemberAsync();
        using (var scope = host.App.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenantId);
            await scope.ServiceProvider.GetRequiredService<ICalendarConnectionStore>().SaveAsync(
                new CalendarConnection("fake", "primary", "Business", CalendarStatus.Connected, "1//secret-refresh-token", DateTimeOffset.UtcNow), Ct);
        }

        using var response = await SendAsync(HttpMethod.Get, CalendarApi.Path, token);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain("secret-refresh-token", text, StringComparison.Ordinal);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_member_can_choose_another_of_the_accounts_calendars()
    {
        var (_, token) = await MemberAsync();
        var (state, code) = await StartAsync(token);
        await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}");

        using var list = await SendAsync(HttpMethod.Get, CalendarApi.Path + "/calendars", token);
        using var chosen = await SendAsync(HttpMethod.Put, CalendarApi.Path, token, new CalendarChoice("fake-second"));
        using var invalid = await SendAsync(HttpMethod.Put, CalendarApi.Path, token, new CalendarChoice("someone-elses-calendar"));

        Assert.Contains("fake-second", await list.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (chosen.StatusCode, invalid.StatusCode));
        Assert.Equal(("fake-second", "Fake second calendar"), ((await StatusAsync(token)).GetProperty("calendarId").GetString(), (await StatusAsync(token)).GetProperty("calendarName").GetString()));
    }

    // --- spec: "Calendar disconnected" ---

    [Fact]
    public async Task Disconnecting_deletes_the_connection()
    {
        var (_, token) = await MemberAsync();
        var (state, code) = await StartAsync(token);
        await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}");

        using var response = await SendAsync(HttpMethod.Delete, CalendarApi.Path, token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False((await StatusAsync(token)).GetProperty("connected").GetBoolean());
    }

    // --- access ---

    [Fact]
    public async Task The_calendar_api_needs_a_signed_in_member()
    {
        var stranger = DashboardTestHost.Token(DashboardTestHost.NewId("user")); // valid token, no membership

        using var anonymous = await SendAsync(HttpMethod.Post, CalendarApi.Path + "/connect", token: null);
        using var noMembership = await SendAsync(HttpMethod.Post, CalendarApi.Path + "/connect", stranger);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden), (anonymous.StatusCode, noMembership.StatusCode));
    }

    [Fact]
    public async Task Another_tenants_calendar_is_not_visible()
    {
        var (_, tokenA) = await MemberAsync();
        var (_, tokenB) = await MemberAsync();
        var (state, code) = await StartAsync(tokenA);
        await CallbackAsync($"code={code}&state={Uri.EscapeDataString(state)}");

        using var calendarsB = await SendAsync(HttpMethod.Get, CalendarApi.Path + "/calendars", tokenB);

        Assert.Equal(HttpStatusCode.NotFound, calendarsB.StatusCode);
        Assert.False((await StatusAsync(tokenB)).GetProperty("connected").GetBoolean());
    }

    /// <summary>The API with dashboard sign-in and the fake calendar, on one test table; redirects are not followed.</summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();

        public DynamoDbTableFixture Table { get; } = new();

        public WebApplicationFactory<Program> App { get; private set; } = null!;

        public HttpClient Client { get; private set; } = null!;

        public IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = Table.TableName });

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            App = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", DashboardTestHost.Audience);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Issuer", DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Value", Convert.ToBase64String(DashboardTestHost.SigningKey));
                web.UseSetting("Calendar:Provider", FakeCalendarProvider.ProviderName);
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
            });
            Client = App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            await App.DisposeAsync();
            await _root.DisposeAsync();
            await Table.DisposeAsync();
        }
    }
}
