namespace DispatchAi.Application.Calendar;

public enum CalendarStatus
{
    Connected,

    /// <summary>The provider rejected the stored credentials, or the calendar is gone: the owner must reconnect.</summary>
    ReconnectNeeded,
}

/// <summary>A business's connected external calendar (calendar-integration spec). One per business.</summary>
/// <param name="Provider">Which <see cref="ICalendarProvider"/> serves it, for example <c>google</c>.</param>
/// <param name="RefreshToken">Plain text only in memory: stores encrypt it and nothing returns or logs it.</param>
public sealed record CalendarConnection(
    string Provider,
    string CalendarId,
    string? CalendarName,
    CalendarStatus Status,
    string RefreshToken,
    DateTimeOffset ConnectedAtUtc);

/// <summary>A time the calendar is busy: <see cref="StartUtc"/> inclusive, <see cref="EndUtc"/> exclusive.</summary>
public sealed record BusyPeriod(DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>An event written for a booking. Its contents are caller details: never logged.</summary>
public sealed record CalendarEvent(DateTimeOffset StartUtc, DateTimeOffset EndUtc, string Summary, string Location, string Description);

public sealed record CalendarInfo(string Id, string Name, bool Primary);

/// <summary>
/// One external calendar service (design C1): Google first, others later. Implementations throw
/// <see cref="CalendarUnavailableException"/> or <see cref="CalendarAccessLostException"/>, never provider types.
/// </summary>
public interface ICalendarProvider
{
    string Name { get; }

    Task<IReadOnlyList<BusyPeriod>> GetBusyAsync(CalendarConnection connection, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Creates the event with this id (design C4: the appointment id, so a retry can check instead of repeating).</summary>
    Task CreateEventAsync(CalendarConnection connection, string eventId, CalendarEvent calendarEvent, CancellationToken cancellationToken = default);

    Task<bool> EventExistsAsync(CalendarConnection connection, string eventId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarConnection connection, CancellationToken cancellationToken = default);
}

/// <summary>The consent (OAuth) side of a provider (design C5).</summary>
public interface ICalendarAuthorization
{
    string Provider { get; }

    /// <summary>Where to send the member to approve access.</summary>
    Uri AuthorizationUrl(string state, string codeChallenge);

    /// <summary>Exchanges the code from the consent redirect for a refresh token.</summary>
    /// <exception cref="CalendarAccessLostException">The provider refused the code.</exception>
    Task<string> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken = default);

    /// <summary>Revokes the credentials at the provider, where it supports that.</summary>
    Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default);
}

/// <summary>The calendar did not answer in time or failed (design C7): offer a callback, keep the connection.</summary>
/// <param name="MayHaveApplied">
/// True if a write was sent and may have taken effect (a timeout or server error after sending): check before undoing.
/// </param>
public sealed class CalendarUnavailableException(string message, bool mayHaveApplied = false, Exception? inner = null) : Exception(message, inner)
{
    public bool MayHaveApplied { get; } = mayHaveApplied;
}

/// <summary>The provider rejected the credentials or the calendar is gone (design C7): the owner must reconnect.</summary>
public sealed class CalendarAccessLostException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The current tenant's calendar connection.</summary>
public interface ICalendarConnectionStore
{
    Task<CalendarConnection?> GetAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(CalendarConnection connection, CancellationToken cancellationToken = default);

    Task DeleteAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// A consent in progress (design C5): created for a signed-in member, used once by the provider's redirect, which is
/// how the redirect (it carries no sign-in) finds its tenant.
/// </summary>
public sealed record CalendarConsent(string State, string TenantId, string UserId, string Provider, string CodeVerifier, DateTimeOffset ExpiresAtUtc);

/// <summary>Consents in progress: platform items, read before any tenant context exists.</summary>
public interface ICalendarConsentStore
{
    Task SaveAsync(CalendarConsent consent, CancellationToken cancellationToken = default);

    /// <summary>Removes and returns the consent; null if it never existed or was already used. Expiry is the caller's check.</summary>
    Task<CalendarConsent?> TakeAsync(string state, CancellationToken cancellationToken = default);
}
