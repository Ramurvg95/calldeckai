using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Scheduling;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Calendar;

/// <summary>The current tenant's connected calendar, as scheduling uses it (calendar design C2, C3, C7).</summary>
public interface IBusinessCalendar
{
    /// <summary>
    /// Units the calendar is busy in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), or null if the business has
    /// no calendar connected (then the internal schedule decides alone).
    /// </summary>
    /// <exception cref="CalendarUnavailableException">The calendar did not answer in time or failed.</exception>
    /// <exception cref="CalendarAccessLostException">The connection needs reconnecting; it is marked so.</exception>
    Task<IReadOnlySet<DateTimeOffset>?> BusyUnitsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, SchedulingSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Writes the appointment's event, if a calendar is connected; false if none is.</summary>
    Task<bool> WriteEventAsync(Appointment appointment, CalendarEvent calendarEvent, CancellationToken cancellationToken = default);

    Task<bool> EventExistsAsync(string appointmentId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the tenant's connection once per request and calls its provider. A provider that rejects the credentials
/// marks the connection <see cref="CalendarStatus.ReconnectNeeded"/>; a connection in that state is never used, so the
/// internal schedule is not used alone while a calendar is connected (design C7).
/// </summary>
public sealed class BusinessCalendar(
    ICalendarConnectionStore connections, IEnumerable<ICalendarProvider> providers, ILogger<BusinessCalendar>? logger = null)
    : IBusinessCalendar
{
    private readonly Dictionary<string, ICalendarProvider> _providers = providers.ToDictionary(p => p.Name, StringComparer.Ordinal);
    private CalendarConnection? _connection;
    private bool _loaded;

    public async Task<IReadOnlySet<DateTimeOffset>?> BusyUnitsAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, SchedulingSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (await ConnectionAsync(cancellationToken) is not { } connection)
        {
            return null;
        }

        var busy = await CallAsync(connection, provider => provider.GetBusyAsync(connection, fromUtc, toUtc, cancellationToken), cancellationToken);
        return busy.SelectMany(p => SlotCalculator.UnitsCovering(p.StartUtc, p.EndUtc, settings.Granularity)).ToHashSet();
    }

    public async Task<bool> WriteEventAsync(Appointment appointment, CalendarEvent calendarEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(appointment);
        if (await ConnectionAsync(cancellationToken) is not { } connection)
        {
            return false;
        }

        await CallAsync(connection, async provider =>
        {
            await provider.CreateEventAsync(connection, appointment.Id, calendarEvent, cancellationToken);
            return true;
        }, cancellationToken);
        return true;
    }

    public async Task<bool> EventExistsAsync(string appointmentId, CancellationToken cancellationToken = default) =>
        await ConnectionAsync(cancellationToken) is { } connection
        && await CallAsync(connection, provider => provider.EventExistsAsync(connection, appointmentId, cancellationToken), cancellationToken);

    private async Task<CalendarConnection?> ConnectionAsync(CancellationToken cancellationToken)
    {
        if (!_loaded)
        {
            _connection = await connections.GetAsync(cancellationToken);
            _loaded = true;
        }

        return _connection;
    }

    private async Task<T> CallAsync<T>(CalendarConnection connection, Func<ICalendarProvider, Task<T>> call, CancellationToken cancellationToken)
    {
        if (connection.Status == CalendarStatus.ReconnectNeeded)
        {
            throw new CalendarAccessLostException("The calendar connection needs reconnecting.");
        }

        if (!_providers.TryGetValue(connection.Provider, out var provider))
        {
            // The API's configuration, not the business's access: the connection is left as it is, so bookings work
            // again as soon as the API runs with the provider (call-flow-fixes F6, found on run 2).
            logger?.LogError(
                "Calendar provider '{Provider}' is not configured; start the API with Calendar:Provider={Provider}. Bookings are refused until then.",
                connection.Provider, connection.Provider);
            throw new CalendarUnavailableException($"Calendar provider '{connection.Provider}' is not configured.");
        }

        try
        {
            return await call(provider);
        }
        catch (CalendarAccessLostException)
        {
            await MarkReconnectNeededAsync(connection, cancellationToken);
            throw;
        }
    }

    private async Task MarkReconnectNeededAsync(CalendarConnection connection, CancellationToken cancellationToken)
    {
        _connection = connection with { Status = CalendarStatus.ReconnectNeeded };
        await connections.SaveAsync(_connection, cancellationToken);
    }
}
