using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.Calendar;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Calendar;

/// <summary>
/// Google Calendar over plain HTTP (calendar design C1, C2, C4, C7). Every request has its own timeout
/// (<see cref="CalendarOptions.RequestTimeoutMilliseconds"/>). Failures are mapped to the two classes of design C7:
/// <see cref="CalendarUnavailableException"/> (timeout, network, 429, 5xx) and <see cref="CalendarAccessLostException"/>
/// (<c>invalid_grant</c>, 403, 404 for the calendar). A 401 is retried once with a fresh access token.
/// </summary>
/// <remarks>
/// Endpoints verified 2026-11-08 on developers.google.com: <c>POST /calendar/v3/freeBusy</c>,
/// <c>POST /calendar/v3/calendars/{id}/events</c> (client-chosen id, base32hex, 5–1024 characters). Not verified (from
/// memory): the event read and calendar list paths, and that a duplicate id answers 409; both are handled conservatively.
/// </remarks>
public sealed class GoogleCalendarProvider(HttpClient http, GoogleAccessTokens tokens, IOptions<CalendarOptions> options) : ICalendarProvider
{
    public const string ProviderName = "google";

    private const string Api = "https://www.googleapis.com/calendar/v3/";

    public string Name => ProviderName;

    public async Task<IReadOnlyList<BusyPeriod>> GetBusyAsync(CalendarConnection connection, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["timeMin"] = fromUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["timeMax"] = toUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["items"] = new JsonArray(new JsonObject { ["id"] = connection.CalendarId }),
        };
        using var response = await SendAsync(connection, () => new HttpRequestMessage(HttpMethod.Post, Api + "freeBusy") { Content = JsonContent.Create(body) }, isWrite: false, cancellationToken);
        Fail(response, writing: false);

        var json = await ReadAsync(response, cancellationToken);
        var calendar = json["calendars"]?[connection.CalendarId];
        if (calendar?["errors"] is JsonArray { Count: > 0 } errors)
        {
            // "notFound" means the calendar is gone or no longer shared with this account.
            throw errors.Any(e => e?["reason"]?.GetValue<string>() == "notFound")
                ? new CalendarAccessLostException("Google: the connected calendar was not found.")
                : new CalendarUnavailableException("Google: free/busy returned an error for the calendar.");
        }

        return
        [
            .. (calendar?["busy"] as JsonArray ?? []).Select(b => new BusyPeriod(
                DateTimeOffset.Parse(b!["start"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(b["end"]!.GetValue<string>(), CultureInfo.InvariantCulture))),
        ];
    }

    public async Task CreateEventAsync(CalendarConnection connection, string eventId, CalendarEvent calendarEvent, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["id"] = eventId,
            ["summary"] = calendarEvent.Summary,
            ["location"] = calendarEvent.Location,
            ["description"] = calendarEvent.Description,
            ["start"] = new JsonObject { ["dateTime"] = calendarEvent.StartUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) },
            ["end"] = new JsonObject { ["dateTime"] = calendarEvent.EndUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) },
        };
        using var response = await SendAsync(
            connection,
            () => new HttpRequestMessage(HttpMethod.Post, $"{Api}calendars/{Uri.EscapeDataString(connection.CalendarId)}/events") { Content = JsonContent.Create(body) },
            isWrite: true,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return; // the id exists already: an earlier attempt did create it
        }

        Fail(response, writing: true);
    }

    public async Task<bool> EventExistsAsync(CalendarConnection connection, string eventId, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            connection,
            () => new HttpRequestMessage(HttpMethod.Get, $"{Api}calendars/{Uri.EscapeDataString(connection.CalendarId)}/events/{Uri.EscapeDataString(eventId)}"),
            isWrite: false,
            cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return false;
        }

        Fail(response, writing: false);
        var json = await ReadAsync(response, cancellationToken);
        return json["status"]?.GetValue<string>() != "cancelled";
    }

    public async Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarConnection connection, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(connection, () => new HttpRequestMessage(HttpMethod.Get, Api + "users/me/calendarList"), isWrite: false, cancellationToken);
        Fail(response, writing: false);
        var json = await ReadAsync(response, cancellationToken);
        return
        [
            .. (json["items"] as JsonArray ?? []).Select(c => new CalendarInfo(
                c!["id"]!.GetValue<string>(),
                c["summaryOverride"]?.GetValue<string>() ?? c["summary"]?.GetValue<string>() ?? c["id"]!.GetValue<string>(),
                c["primary"]?.GetValue<bool>() == true)),
        ];
    }

    /// <summary>Sends with a bearer token and the per-request timeout; a 401 gets one retry with a fresh token.</summary>
    private async Task<HttpResponseMessage> SendAsync(CalendarConnection connection, Func<HttpRequestMessage> build, bool isWrite, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var token = await tokens.GetAsync(connection.RefreshToken, cancellationToken);
            using var request = build();
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var response = await TimedAsync(() => http.SendAsync(request, cancellationToken), isWrite, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 1)
            {
                response.Dispose();
                tokens.Forget(connection.RefreshToken);
                continue;
            }

            return response;
        }
    }

    private async Task<HttpResponseMessage> TimedAsync(Func<Task<HttpResponseMessage>> send, bool isWrite, CancellationToken cancellationToken)
    {
        try
        {
            return await send().WaitAsync(TimeSpan.FromMilliseconds(options.Value.RequestTimeoutMilliseconds), cancellationToken);
        }
        catch (TimeoutException exception)
        {
            throw new CalendarUnavailableException("Google: no answer in time.", mayHaveApplied: isWrite, exception);
        }
        catch (HttpRequestException exception)
        {
            throw new CalendarUnavailableException("Google: the request failed.", mayHaveApplied: isWrite, exception);
        }
    }

    /// <summary>Design C7: which failures mean "try a callback" and which mean "reconnect".</summary>
    private static void Fail(HttpResponseMessage response, bool writing)
    {
        var status = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            throw new CalendarAccessLostException($"Google: HTTP {status}.");
        }

        throw new CalendarUnavailableException($"Google: HTTP {status}.", mayHaveApplied: writing && status >= 500);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken)
        ?? throw new CalendarUnavailableException("Google: empty response.");
}

/// <summary>
/// Google's OAuth endpoints (calendar design C5, C6): the consent URL, exchanging the code, refreshing and revoking.
/// Access tokens are cached in memory per instance, keyed by a hash of the refresh token, until a minute before they
/// expire. Nothing here logs a token or the client secret.
/// </summary>
/// <remarks>
/// Not verified (from memory, check when the owner creates the client): the authorization endpoint and its
/// <c>access_type=offline</c> / <c>prompt=consent</c> parameters (needed for a refresh token), the token endpoint and
/// the revoke endpoint. Verified 2026-11-08: refresh tokens of a "Testing" app expire after 7 days.
/// </remarks>
public sealed class GoogleAccessTokens(HttpClient http, IOptions<CalendarOptions> options, TimeProvider clock) : ICalendarAuthorization
{
    public const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";

    /// <summary>Design C5: availability, events on calendars the user owns, and the list of calendars to choose from.</summary>
    public static readonly IReadOnlyList<string> Scopes =
    [
        "https://www.googleapis.com/auth/calendar.freebusy",
        "https://www.googleapis.com/auth/calendar.events.owned",
        "https://www.googleapis.com/auth/calendar.calendarlist.readonly",
    ];

    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> Cache = new(StringComparer.Ordinal);

    public string Provider => GoogleCalendarProvider.ProviderName;

    public Uri AuthorizationUrl(string state, string codeChallenge)
    {
        var google = options.Value.Google;
        var query = new Dictionary<string, string>
        {
            ["client_id"] = google.ClientId ?? "",
            ["redirect_uri"] = options.Value.RedirectUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', Scopes),
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["access_type"] = "offline",
            ["prompt"] = "consent",
        };
        return new Uri(AuthorizationEndpoint + "?" + string.Join('&', query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}")));
    }

    public async Task<string> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken = default)
    {
        var json = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = options.Value.RedirectUri,
        }, cancellationToken);
        var refresh = json["refresh_token"]?.GetValue<string>()
            ?? throw new CalendarAccessLostException("Google: the consent did not include offline access.");
        if (json["access_token"]?.GetValue<string>() is { } access)
        {
            Remember(refresh, access, json);
        }

        return refresh;
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        Forget(refreshToken);
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken });
        try
        {
            using var response = await http.PostAsync(RevokeEndpoint, content, cancellationToken).WaitAsync(Timeout, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            // Best effort: the stored credentials are deleted either way.
        }
    }

    /// <summary>A valid access token for this refresh token.</summary>
    public async Task<string> GetAsync(string refreshToken, CancellationToken cancellationToken)
    {
        if (Cache.TryGetValue(Key(refreshToken), out var cached) && cached.ExpiresAt > clock.GetUtcNow())
        {
            return cached.Token;
        }

        var json = await PostTokenAsync(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, cancellationToken);
        var access = json["access_token"]?.GetValue<string>() ?? throw new CalendarUnavailableException("Google: no access token in the response.");
        Remember(refreshToken, access, json);
        return access;
    }

    public void Forget(string refreshToken) => Cache.TryRemove(Key(refreshToken), out _);

    private TimeSpan Timeout => TimeSpan.FromMilliseconds(options.Value.RequestTimeoutMilliseconds);

    private async Task<JsonNode> PostTokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        var google = options.Value.Google;
        if (string.IsNullOrWhiteSpace(google.ClientId) || string.IsNullOrWhiteSpace(google.ClientSecret))
        {
            throw new CalendarAccessLostException("Google: Calendar:Google:ClientId and ClientSecret are not configured.");
        }

        form["client_id"] = google.ClientId;
        form["client_secret"] = google.ClientSecret;
        using var content = new FormUrlEncodedContent(form);
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(TokenEndpoint, content, cancellationToken).WaitAsync(Timeout, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            throw new CalendarUnavailableException("Google: the token request failed.", inner: exception);
        }

        using (response)
        {
            var json = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (response.IsSuccessStatusCode && json is not null)
            {
                return json;
            }

            // invalid_grant: the refresh token expired (7 days in Testing), was revoked, or the code was already used.
            if ((int)response.StatusCode is >= 400 and < 500)
            {
                throw new CalendarAccessLostException($"Google: the token request was refused ({json?["error"]?.GetValue<string>() ?? "HTTP " + (int)response.StatusCode}).");
            }

            throw new CalendarUnavailableException($"Google: token endpoint HTTP {(int)response.StatusCode}.");
        }
    }

    private void Remember(string refreshToken, string accessToken, JsonNode json)
    {
        var seconds = json["expires_in"]?.GetValue<int>() ?? 3600;
        Cache[Key(refreshToken)] = (accessToken, clock.GetUtcNow().AddSeconds(seconds - 60));
    }

    private static string Key(string refreshToken) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
}
