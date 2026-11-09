using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DispatchAi.Application.Calendar;
using DispatchAi.Infrastructure.Calendar;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Calendar;

/// <summary>
/// Calendar task 4.1: the Google adapter against a stub HTTP handler with the documented response shapes. No request
/// leaves the machine.
/// </summary>
public sealed class GoogleCalendarProviderTests
{
    private static readonly CalendarConnection Connection =
        new("google", "owner@example.com", "Business", CalendarStatus.Connected, "refresh-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow);

    private static readonly DateTimeOffset From = new(2026, 11, 30, 14, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Stub : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> _answers = new();

        public List<(HttpMethod Method, string Url, string? Body, string? Authorization)> Requests { get; } = [];

        public Stub Then(HttpStatusCode status, string json = "{}") => Then(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") }));

        public Stub Then(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer)
        {
            _answers.Enqueue(answer);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization?.ToString()));
            return await _answers.Dequeue()(request);
        }
    }

    private const string Token = """{ "access_token": "access-1", "expires_in": 3599, "token_type": "Bearer" }""";

    private static (GoogleCalendarProvider Provider, Stub Http) Google(int timeoutMilliseconds = 1500)
    {
        var stub = new Stub();
        var options = Options.Create(new CalendarOptions
        {
            RequestTimeoutMilliseconds = timeoutMilliseconds,
            Google = new GoogleCalendarOptions { ClientId = "client-id", ClientSecret = "client-secret" },
        });
        var http = new HttpClient(stub);
        return (new GoogleCalendarProvider(http, new GoogleAccessTokens(http, options, TimeProvider.System), options), stub);
    }

    private static CalendarConnection NewConnection() => Connection with { RefreshToken = "refresh-" + Guid.NewGuid().ToString("N") };

    // --- free/busy ---

    [Fact]
    public async Task Free_busy_sends_the_documented_request_and_reads_the_busy_periods()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.OK, """
            { "kind": "calendar#freeBusy", "calendars": { "owner@example.com": { "busy": [
                { "start": "2026-11-30T16:00:00Z", "end": "2026-11-30T17:00:00Z" },
                { "start": "2026-11-30T12:30:00-06:00", "end": "2026-11-30T13:00:00-06:00" } ] } } }
            """);

        var busy = await google.GetBusyAsync(NewConnection(), From, From.AddDays(14), Ct);

        Assert.Equal([(new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero)),
                      (new DateTimeOffset(2026, 11, 30, 18, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 30, 19, 0, 0, TimeSpan.Zero))],
            busy.Select(b => (b.StartUtc.ToUniversalTime(), b.EndUtc.ToUniversalTime())));
        var (method, url, body, authorization) = http.Requests[1];
        Assert.Equal((HttpMethod.Post, "https://www.googleapis.com/calendar/v3/freeBusy", "Bearer access-1"), (method, url, authorization));
        var json = JsonNode.Parse(body!)!;
        Assert.Equal(("2026-11-30T14:00:00Z", "2026-12-14T14:00:00Z", "owner@example.com"),
            (json["timeMin"]!.GetValue<string>(), json["timeMax"]!.GetValue<string>(), json["items"]![0]!["id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_token_request_carries_the_client_and_refresh_token_and_is_cached()
    {
        var (google, http) = Google();
        var connection = NewConnection();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.OK, """{ "calendars": {} }""").Then(HttpStatusCode.OK, """{ "calendars": {} }""");

        await google.GetBusyAsync(connection, From, From.AddDays(1), Ct);
        await google.GetBusyAsync(connection, From, From.AddDays(1), Ct);

        Assert.Equal(3, http.Requests.Count); // one token request for two calls
        Assert.Equal("https://oauth2.googleapis.com/token", http.Requests[0].Url);
        Assert.Contains("grant_type=refresh_token", http.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("client_id=client-id", http.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("refresh_token=" + connection.RefreshToken, http.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_calendar_reported_not_found_means_reconnect()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.OK, """
            { "calendars": { "owner@example.com": { "errors": [ { "domain": "global", "reason": "notFound" } ], "busy": [] } } }
            """);

        await Assert.ThrowsAsync<CalendarAccessLostException>(() => google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
    }

    // --- events ---

    [Fact]
    public async Task Creating_an_event_sends_its_id_times_and_details_without_invitations()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.OK, """{ "id": "abc123def4567890" }""");

        await google.CreateEventAsync(NewConnection(), "abc123def4567890", new CalendarEvent(From, From.AddHours(2), "Active water leak: Pat", "1 Main St 62701", "Summary."), Ct);

        var (method, url, body, _) = http.Requests[1];
        Assert.Equal((HttpMethod.Post, "https://www.googleapis.com/calendar/v3/calendars/owner%40example.com/events"), (method, url));
        var json = JsonNode.Parse(body!)!;
        Assert.Equal(("abc123def4567890", "Active water leak: Pat", "1 Main St 62701", "2026-11-30T14:00:00Z", "2026-11-30T16:00:00Z"),
            (json["id"]!.GetValue<string>(), json["summary"]!.GetValue<string>(), json["location"]!.GetValue<string>(),
             json["start"]!["dateTime"]!.GetValue<string>(), json["end"]!["dateTime"]!.GetValue<string>()));
        Assert.Null(json["attendees"]); // nobody is invited; sendUpdates is not set (default false, verified)
        Assert.DoesNotContain("sendUpdates", url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_duplicate_event_id_counts_as_created()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.Conflict, """{ "error": { "code": 409, "message": "The requested identifier already exists." } }""");

        await google.CreateEventAsync(NewConnection(), "abc123def4567890", new CalendarEvent(From, From.AddHours(2), "s", "l", "d"), Ct);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{ "id": "e1", "status": "confirmed" }""", true)]
    [InlineData(HttpStatusCode.OK, """{ "id": "e1", "status": "cancelled" }""", false)]
    [InlineData(HttpStatusCode.NotFound, """{ "error": { "code": 404 } }""", false)]
    [InlineData(HttpStatusCode.Gone, """{ "error": { "code": 410 } }""", false)]
    public async Task An_event_exists_unless_it_is_missing_or_cancelled(HttpStatusCode status, string body, bool exists)
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(status, body);

        Assert.Equal(exists, await google.EventExistsAsync(NewConnection(), "e1", Ct));
        Assert.Equal("https://www.googleapis.com/calendar/v3/calendars/owner%40example.com/events/e1", http.Requests[1].Url);
    }

    [Fact]
    public async Task The_calendar_list_marks_the_primary_calendar()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.OK, """
            { "items": [ { "id": "owner@example.com", "summary": "Owner", "primary": true }, { "id": "jobs@group.calendar.google.com", "summary": "Jobs", "summaryOverride": "Our jobs" } ] }
            """);

        var calendars = await google.ListCalendarsAsync(NewConnection(), Ct);

        Assert.Equal([("owner@example.com", "Owner", true), ("jobs@group.calendar.google.com", "Our jobs", false)], calendars.Select(c => (c.Id, c.Name, c.Primary)));
    }

    // --- failure classes (design C7) ---

    [Fact]
    public async Task A_401_is_retried_once_with_a_fresh_token()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.Unauthorized).Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.OK, """{ "calendars": {} }""");

        Assert.Empty(await google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
        Assert.Equal(4, http.Requests.Count);
    }

    [Fact]
    public async Task A_second_401_means_reconnect()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.Unauthorized).Then(HttpStatusCode.OK, Token).Then(HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<CalendarAccessLostException>(() => google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
    }

    [Fact]
    public async Task An_expired_or_revoked_refresh_token_means_reconnect()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.BadRequest, """{ "error": "invalid_grant", "error_description": "Token has been expired or revoked." }""");

        var error = await Assert.ThrowsAsync<CalendarAccessLostException>(() => google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
        Assert.Contains("invalid_grant", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Lost_access_to_the_calendar_means_reconnect(HttpStatusCode status)
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(status);

        await Assert.ThrowsAsync<CalendarAccessLostException>(() => google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task Throttling_and_server_errors_mean_unavailable(HttpStatusCode status, bool writeMayHaveApplied)
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(status).Then(HttpStatusCode.OK, Token).Then(status);

        await Assert.ThrowsAsync<CalendarUnavailableException>(() => google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
        var write = await Assert.ThrowsAsync<CalendarUnavailableException>(() =>
            google.CreateEventAsync(NewConnection(), "abc123def4567890", new CalendarEvent(From, From.AddHours(2), "s", "l", "d"), Ct));
        Assert.Equal(writeMayHaveApplied, write.MayHaveApplied);
    }

    [Fact]
    public async Task A_slow_answer_is_unavailable_within_the_request_timeout_and_a_write_may_have_applied()
    {
        var (google, http) = Google(timeoutMilliseconds: 200);
        http.Then(HttpStatusCode.OK, Token).Then(async request =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var timer = System.Diagnostics.Stopwatch.StartNew();

        var error = await Assert.ThrowsAsync<CalendarUnavailableException>(() =>
            google.CreateEventAsync(NewConnection(), "abc123def4567890", new CalendarEvent(From, From.AddHours(2), "s", "l", "d"), Ct));

        Assert.True(error.MayHaveApplied);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2), $"Gave up after {timer.Elapsed.TotalMilliseconds:F0} ms.");
    }

    [Fact]
    public async Task A_network_failure_is_unavailable()
    {
        var (google, http) = Google();
        http.Then(HttpStatusCode.OK, Token).Then(_ => throw new HttpRequestException("connection refused"));

        await Assert.ThrowsAsync<CalendarUnavailableException>(() => google.GetBusyAsync(NewConnection(), From, From.AddDays(1), Ct));
    }

    // --- consent ---

    [Fact]
    public void The_consent_url_asks_for_offline_access_with_pkce_and_the_three_scopes_only()
    {
        var options = Options.Create(new CalendarOptions { RedirectUri = "http://localhost:5173/api/calendar/callback", Google = new GoogleCalendarOptions { ClientId = "client-id" } });

        var url = new GoogleAccessTokens(new HttpClient(new Stub()), options, TimeProvider.System).AuthorizationUrl("state-1", "challenge-1");

        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", url.GetLeftPart(UriPartial.Path));
        Assert.Equal(("client-id", "http://localhost:5173/api/calendar/callback", "code", "state-1", "challenge-1", "S256", "offline"),
            (query["client_id"], query["redirect_uri"], query["response_type"], query["state"], query["code_challenge"], query["code_challenge_method"], query["access_type"]));
        Assert.Equal(GoogleAccessTokens.Scopes, query["scope"]!.Split(' '));
    }

    [Fact]
    public async Task Exchanging_the_code_returns_the_refresh_token()
    {
        var stub = new Stub().Then(HttpStatusCode.OK, """{ "access_token": "a", "expires_in": 3599, "refresh_token": "1//refresh", "scope": "x" }""");
        var options = Options.Create(new CalendarOptions { Google = new GoogleCalendarOptions { ClientId = "client-id", ClientSecret = "client-secret" } });

        var refresh = await new GoogleAccessTokens(new HttpClient(stub), options, TimeProvider.System).ExchangeCodeAsync("code-1", "verifier-1", Ct);

        Assert.Equal("1//refresh", refresh);
        Assert.Contains("grant_type=authorization_code", stub.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("code_verifier=verifier-1", stub.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_client_id_and_secret_nothing_is_sent()
    {
        var stub = new Stub();
        var options = Options.Create(new CalendarOptions());

        await Assert.ThrowsAsync<CalendarAccessLostException>(() => new GoogleAccessTokens(new HttpClient(stub), options, TimeProvider.System).ExchangeCodeAsync("code", "verifier", Ct));
        Assert.Empty(stub.Requests);
    }
}
