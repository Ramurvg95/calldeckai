using DispatchAi.Application.Calendar;
using DispatchAi.Infrastructure.Calendar;

namespace DispatchAi.IntegrationTests.Contracts;

/// <summary>
/// What every <see cref="ICalendarProvider"/> must do (calendar design C1). Runs against the fake here; a real
/// provider can run the same suite against a test calendar (never in the default test run: no network, no account).
/// </summary>
public abstract class CalendarProviderContract
{
    private static readonly DateTimeOffset Monday10 = new(2027, 1, 4, 16, 0, 0, TimeSpan.Zero); // 10:00 in Chicago

    protected abstract ICalendarProvider Provider { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CalendarConnection Connection(string calendarId) =>
        new("contract", calendarId, "Test calendar", CalendarStatus.Connected, "refresh-token", DateTimeOffset.UtcNow);

    private static CalendarEvent Event(DateTimeOffset start, TimeSpan length) =>
        new(start, start + length, "Test booking", "1 Main Street, Springfield 62701", "Contract test.");

    private static string NewCalendar() => "cal-" + Guid.NewGuid().ToString("N");

    private static string NewEventId() => Guid.NewGuid().ToString("N"); // like an appointment id: base32hex-safe

    [Fact]
    public async Task A_created_event_is_busy_for_its_whole_time()
    {
        var calendar = Connection(NewCalendar());

        await Provider.CreateEventAsync(calendar, NewEventId(), Event(Monday10, TimeSpan.FromHours(2)), Ct);

        var busy = Assert.Single(await Provider.GetBusyAsync(calendar, Monday10.AddHours(-4), Monday10.AddHours(4), Ct));
        Assert.Equal((Monday10, Monday10.AddHours(2)), (busy.StartUtc, busy.EndUtc));
    }

    [Fact]
    public async Task Busy_time_starts_inclusive_and_ends_exclusive()
    {
        var calendar = Connection(NewCalendar());
        await Provider.CreateEventAsync(calendar, NewEventId(), Event(Monday10, TimeSpan.FromHours(1)), Ct);

        Assert.Empty(await Provider.GetBusyAsync(calendar, Monday10.AddHours(1), Monday10.AddHours(3), Ct)); // starts at the end
        Assert.Empty(await Provider.GetBusyAsync(calendar, Monday10.AddHours(-2), Monday10, Ct));          // ends at the start
        Assert.Single(await Provider.GetBusyAsync(calendar, Monday10.AddMinutes(59), Monday10.AddHours(2), Ct));
    }

    [Fact]
    public async Task An_event_exists_only_after_it_was_created()
    {
        var calendar = Connection(NewCalendar());
        var id = NewEventId();

        Assert.False(await Provider.EventExistsAsync(calendar, id, Ct));
        await Provider.CreateEventAsync(calendar, id, Event(Monday10, TimeSpan.FromHours(2)), Ct);
        Assert.True(await Provider.EventExistsAsync(calendar, id, Ct));
    }

    [Fact]
    public async Task The_same_event_id_is_never_created_twice()
    {
        var calendar = Connection(NewCalendar());
        var id = NewEventId();
        await Provider.CreateEventAsync(calendar, id, Event(Monday10, TimeSpan.FromHours(2)), Ct);

        try
        {
            await Provider.CreateEventAsync(calendar, id, Event(Monday10.AddDays(1), TimeSpan.FromHours(2)), Ct);
        }
        catch (CalendarUnavailableException)
        {
            // A provider may refuse the duplicate instead of ignoring it; either way it is not created again.
        }

        Assert.Single(await Provider.GetBusyAsync(calendar, Monday10.AddDays(-1), Monday10.AddDays(3), Ct));
    }

    [Fact]
    public async Task Calendars_are_separate()
    {
        var first = Connection(NewCalendar());
        await Provider.CreateEventAsync(first, NewEventId(), Event(Monday10, TimeSpan.FromHours(2)), Ct);

        Assert.Empty(await Provider.GetBusyAsync(Connection(NewCalendar()), Monday10.AddHours(-4), Monday10.AddHours(4), Ct));
    }

    [Fact]
    public async Task The_calendar_list_has_a_primary_calendar()
    {
        Assert.Single(await Provider.ListCalendarsAsync(Connection(NewCalendar()), Ct), c => c.Primary);
    }
}

public sealed class FakeCalendarProviderContract : CalendarProviderContract
{
    protected override ICalendarProvider Provider { get; } = new FakeCalendarProvider();
}
