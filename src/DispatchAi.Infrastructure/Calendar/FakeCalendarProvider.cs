using System.Collections.Concurrent;
using DispatchAi.Application.Calendar;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Calendar;

/// <summary>
/// An in-memory calendar (design C1) for tests and for local development before a Google account exists
/// (<c>Calendar:Provider = fake</c>). Events are kept per calendar id for the life of the process. Switches simulate
/// a slow, failing or credential-rejecting provider, and a write that fails after it took effect; every request is
/// counted, so a test can prove the calendar was not touched.
/// </summary>
public sealed class FakeCalendarProvider : ICalendarProvider
{
    public const string ProviderName = "fake";

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, CalendarEvent>> _events = new(StringComparer.Ordinal);
    private int _requests;

    public string Name => ProviderName;

    /// <summary>Requests answered or refused so far, for all calendars.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>Added before every answer; honours cancellation, as a real HTTP call would.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Every request throws <see cref="CalendarUnavailableException"/>.</summary>
    public bool Failing { get; set; }

    /// <summary>Every request throws <see cref="CalendarAccessLostException"/> (expired or revoked credentials).</summary>
    public bool RejectingCredentials { get; set; }

    /// <summary>Event creation stores the event, then throws an ambiguous <see cref="CalendarUnavailableException"/>.</summary>
    public bool FailingAfterWrite { get; set; }

    /// <summary>Event creation throws before storing anything.</summary>
    public bool FailingWrites { get; set; }

    /// <summary>Adds an event as if the owner had created it in the calendar by hand.</summary>
    public void AddEvent(string calendarId, string eventId, CalendarEvent calendarEvent) => Calendar(calendarId)[eventId] = calendarEvent;

    public IReadOnlyDictionary<string, CalendarEvent> Events(string calendarId) => Calendar(calendarId);

    /// <summary>Back to an empty, healthy calendar (switches off, counter kept).</summary>
    public void Reset()
    {
        _events.Clear();
        Delay = TimeSpan.Zero;
        Failing = RejectingCredentials = FailingAfterWrite = FailingWrites = false;
    }

    public async Task<IReadOnlyList<BusyPeriod>> GetBusyAsync(CalendarConnection connection, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        await RequestAsync(cancellationToken);
        return
        [
            .. Calendar(connection.CalendarId).Values
                .Where(e => e.StartUtc < toUtc && e.EndUtc > fromUtc)
                .OrderBy(e => e.StartUtc)
                .Select(e => new BusyPeriod(e.StartUtc, e.EndUtc)),
        ];
    }

    public async Task CreateEventAsync(CalendarConnection connection, string eventId, CalendarEvent calendarEvent, CancellationToken cancellationToken = default)
    {
        await RequestAsync(cancellationToken);
        if (FailingWrites)
        {
            throw new CalendarUnavailableException("Fake calendar: write failed.");
        }

        // Like a provider-assigned id: an existing id is not overwritten.
        Calendar(connection.CalendarId).TryAdd(eventId, calendarEvent);
        if (FailingAfterWrite)
        {
            throw new CalendarUnavailableException("Fake calendar: no answer after the write.", mayHaveApplied: true);
        }
    }

    public async Task<bool> EventExistsAsync(CalendarConnection connection, string eventId, CancellationToken cancellationToken = default)
    {
        await RequestAsync(cancellationToken, ignoreWriteFailures: true);
        return Calendar(connection.CalendarId).ContainsKey(eventId);
    }

    public async Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarConnection connection, CancellationToken cancellationToken = default)
    {
        await RequestAsync(cancellationToken);
        return [new CalendarInfo("primary", "Fake business calendar", Primary: true), new CalendarInfo("fake-second", "Fake second calendar", Primary: false)];
    }

    private async Task RequestAsync(CancellationToken cancellationToken, bool ignoreWriteFailures = false)
    {
        Interlocked.Increment(ref _requests);
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (RejectingCredentials)
        {
            throw new CalendarAccessLostException("Fake calendar: credentials rejected.");
        }

        if (Failing && !ignoreWriteFailures)
        {
            throw new CalendarUnavailableException("Fake calendar: unavailable.");
        }
    }

    private ConcurrentDictionary<string, CalendarEvent> Calendar(string calendarId) => _events.GetOrAdd(calendarId, _ => new(StringComparer.Ordinal));
}

/// <summary>
/// The consent side of the fake (local development): the "consent page" is our own callback, so the dashboard flow
/// can be tried end to end without Google.
/// </summary>
public sealed class FakeCalendarAuthorization(IOptions<CalendarOptions> options) : ICalendarAuthorization
{
    public const string Code = "fake-consent-code";

    public string Provider => FakeCalendarProvider.ProviderName;

    public Uri AuthorizationUrl(string state, string codeChallenge) =>
        new($"{options.Value.RedirectUri}?code={Code}&state={Uri.EscapeDataString(state)}");

    public Task<string> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken = default) =>
        code == Code
            ? Task.FromResult("fake-refresh-" + Guid.NewGuid().ToString("N"))
            : throw new CalendarAccessLostException("Fake calendar: unknown consent code.");

    public Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Section <c>Calendar</c>.</summary>
public sealed class CalendarOptions
{
    public const string SectionName = "Calendar";

    /// <summary><c>google</c>, <c>fake</c> (local development), or empty: calendars cannot be connected.</summary>
    public string? Provider { get; set; }

    /// <summary>Where the provider sends the member back to: the dashboard's <c>/api/calendar/callback</c>.</summary>
    public string RedirectUri { get; set; } = "http://localhost:5173/api/calendar/callback";

    /// <summary>Time each provider request may take (design C3: several fit in the 4 s tool budget).</summary>
    public int RequestTimeoutMilliseconds { get; set; } = 1500;

    public GoogleCalendarOptions Google { get; set; } = new();
}

/// <summary>The Google OAuth client (User Secrets locally, Parameter Store in Stage 2). Never logged.</summary>
public sealed class GoogleCalendarOptions
{
    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }
}
