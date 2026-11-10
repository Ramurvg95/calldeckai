using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Calendar;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.Infrastructure.Workflows;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Calendar;

/// <summary>
/// Calendar tasks 2.1 and 3.2–3.4 at the booking-service level: the real service and schedule store on DynamoDB Local,
/// the real <see cref="BusinessCalendar"/>, and the fake calendar (calendar-integration spec).
/// </summary>
public sealed class CalendarSchedulingTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly string Workflows = Path.Combine(AppContext.BaseDirectory, "workflows");

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Workflows, "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Workflows, "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);   // Sunday
    private static readonly DateOnly Monday = new(2026, 11, 30);
    private static readonly DateTimeOffset Monday10 = new(2026, 11, 30, 16, 0, 0, TimeSpan.Zero); // 10:00 CST
    private static readonly DateTimeOffset Monday14 = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero); // 14:00 CST

    private static readonly BusinessProfile Profile = new("Main Street Services", "America/Chicago",
        [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
            .Select(d => new BusinessHours(d, new(8, 0), new(17, 0)))],
        "Springfield", ["62701"], "Hi", "", "", ["plumbing", "electrical"]);

    private static readonly SchedulingSettings Settings = SchedulingSettings.Default; // 2 h slots

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Business(string TenantId, AppointmentBookingService Service, FakeCalendarProvider Calendar, InMemoryConnectionStore Connection);

    /// <summary>A fresh tenant; with a connected fake calendar unless <paramref name="connected"/> is false.</summary>
    private Business NewBusiness(bool connected = true)
    {
        var tenantId = $"tenant-{Guid.NewGuid():N}";
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var fake = new FakeCalendarProvider();
        var connection = new InMemoryConnectionStore(connected
            ? new CalendarConnection(FakeCalendarProvider.ProviderName, "primary", "Business", CalendarStatus.Connected, "refresh", Now)
            : null);
        var service = new AppointmentBookingService(new DynamoScheduleStore(table, new TenantKeys(context)), new FixedTime(Now), new BusinessCalendar(connection, [fake]));
        return new Business(tenantId, service, fake, connection);
    }

    private static CalendarEvent OwnerEvent(DateTimeOffset start, TimeSpan length) => new(start, start + length, "Dentist", "", "Added by hand.");

    private static BookingDetails Details(DateTimeOffset start) =>
        new(start, "Pat Caller", "+15555550123", "1 Main Street, Springfield 62701", "conv-1", "Active water leak", "Customer reports active water leak.");

    private static (IntakeState State, CategoryDefinition? Category) CompleteLeak()
    {
        var definition = Registry.Value.GetLatest("plumbing")!;
        var answers = new[]
        {
            new SubmittedAnswer("leak_location", AnswerValue.Of("ceiling")), new SubmittedAnswer("water_flowing_now", AnswerValue.Of(true)),
            new SubmittedAnswer("near_electrical", AnswerValue.Of(false)), new SubmittedAnswer("started_when", AnswerValue.Of("an hour ago")),
        };
        var state = IntakeEngine.Apply(new IntakeOfferings([definition], [.. Registry.Value.Latest]), Rules.Value, IntakeState.Empty,
            new IntakeUpdate("my ceiling is leaking", answers, CategoryHint: "active_leak")).State;
        return (state, definition.Categories.Single(c => c.Id == state.CategoryId));
    }

    private async Task<int> AppointmentsAsync(string tenantId)
    {
        var page = await fixture.Client.QueryAsync(new QueryRequest
        {
            TableName = fixture.TableName,
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :appt)",
            ExpressionAttributeValues = new() { [":pk"] = new() { S = "T#" + tenantId }, [":appt"] = new() { S = DynamoScheduleStore.AppointmentPrefix } },
            ConsistentRead = true,
        }, Ct);
        return page.Items.Count;
    }

    private static async Task<IReadOnlyList<Slot>> MondaySlotsAsync(Business business) =>
        ((AvailabilityOffered)await business.Service.CheckAvailabilityAsync(Profile, Settings, CompleteLeak().State, CompleteLeak().Category, Rules.Value, Monday, Ct))
        .Availability.Slots;

    // --- spec: "Availability comes from the connected calendar" ---

    [Fact]
    public async Task A_busy_calendar_event_blocks_the_slot()
    {
        var business = NewBusiness();
        business.Calendar.AddEvent("primary", "owner-1", OwnerEvent(Monday10, TimeSpan.FromHours(1)));

        var slots = await MondaySlotsAsync(business);

        Assert.NotEmpty(slots);
        Assert.DoesNotContain(slots, s => s.StartUtc < Monday10.AddHours(1) && s.EndUtc > Monday10);
    }

    [Fact]
    public async Task Offered_times_are_free_in_the_calendar_and_not_booked_internally()
    {
        var business = NewBusiness();
        business.Calendar.AddEvent("primary", "owner-1", OwnerEvent(Monday10, TimeSpan.FromHours(1)));
        Assert.IsType<BookingConfirmed>(await business.Service.BookAsync(Profile, Settings, Details(Monday14), Ct));

        var slots = await MondaySlotsAsync(business);

        Assert.All(slots, s =>
        {
            Assert.False(s.StartUtc < Monday10.AddHours(1) && s.EndUtc > Monday10, "overlaps the calendar event");
            Assert.False(s.StartUtc < Monday14.AddHours(2) && s.EndUtc > Monday14, "overlaps the internal booking");
        });
    }

    [Fact]
    public async Task With_no_calendar_connected_availability_is_the_internal_schedule()
    {
        var business = NewBusiness(connected: false);
        var internalOnly = new AppointmentBookingService(new NoStore(), new FixedTime(Now));

        var withService = await MondaySlotsAsync(business);
        var expected = ((AvailabilityOffered)await internalOnly.CheckAvailabilityAsync(Profile, Settings, CompleteLeak().State, CompleteLeak().Category, Rules.Value, Monday, Ct)).Availability.Slots;

        Assert.Equal(expected.Select(s => s.StartUtc), withService.Select(s => s.StartUtc));
        Assert.Equal(0, business.Calendar.Requests);
    }

    // --- spec: "Bookings are written into the connected calendar" ---

    [Fact]
    public async Task Booking_creates_a_calendar_event()
    {
        var business = NewBusiness();

        var confirmed = Assert.IsType<BookingConfirmed>(await business.Service.BookAsync(Profile, Settings, Details(Monday14), Ct));

        var calendarEvent = Assert.Single(business.Calendar.Events("primary"));
        Assert.Equal(confirmed.Appointment.Id, calendarEvent.Key); // design C4: event id = appointment id
        Assert.Equal((Monday14, Monday14.AddHours(2), "1 Main Street, Springfield 62701"), (calendarEvent.Value.StartUtc, calendarEvent.Value.EndUtc, calendarEvent.Value.Location));
        Assert.Equal("Active water leak: Pat Caller", calendarEvent.Value.Summary);
        Assert.Contains("Callback: +15555550123", calendarEvent.Value.Description, StringComparison.Ordinal);
        Assert.Equal(1, await AppointmentsAsync(business.TenantId));
    }

    [Fact]
    public async Task A_slot_filled_in_the_calendar_after_it_was_offered_is_not_booked()
    {
        var business = NewBusiness();
        var offered = (await MondaySlotsAsync(business))[0].StartUtc;
        business.Calendar.AddEvent("primary", "owner-2", OwnerEvent(offered.AddMinutes(30), TimeSpan.FromMinutes(30)));

        var result = await business.Service.BookAsync(Profile, Settings, Details(offered), Ct);

        var taken = Assert.IsType<BookingSlotTaken>(result);
        Assert.NotEmpty(taken.Alternatives);
        Assert.Equal(0, await AppointmentsAsync(business.TenantId));
    }

    // --- spec: "A failed calendar write leaves nothing booked" ---

    [Fact]
    public async Task A_failed_calendar_write_keeps_nothing_and_the_slot_can_be_booked_again()
    {
        var business = NewBusiness();
        business.Calendar.FailingWrites = true;

        await Assert.ThrowsAsync<CalendarUnavailableException>(() => business.Service.BookAsync(Profile, Settings, Details(Monday14), Ct));

        Assert.Equal(0, await AppointmentsAsync(business.TenantId));
        Assert.Empty(business.Calendar.Events("primary"));
        business.Calendar.FailingWrites = false;
        Assert.IsType<BookingConfirmed>(await business.Service.BookAsync(Profile, Settings, Details(Monday14), Ct));
    }

    [Fact]
    public async Task An_ambiguous_write_that_did_create_the_event_is_kept()
    {
        var business = NewBusiness();
        business.Calendar.FailingAfterWrite = true;

        var confirmed = Assert.IsType<BookingConfirmed>(await business.Service.BookAsync(Profile, Settings, Details(Monday14), Ct));

        Assert.Equal(confirmed.Appointment.Id, Assert.Single(business.Calendar.Events("primary")).Key);
        Assert.Equal(1, await AppointmentsAsync(business.TenantId));
    }

    // --- spec: "Safety refusal comes before any calendar access" ---

    [Fact]
    public async Task An_escalated_call_is_refused_without_touching_the_calendar()
    {
        var business = NewBusiness();
        var (state, category) = CompleteLeak();
        var escalated = state with { EscalatedRuleId = "electrical_arcing" };

        var availability = await business.Service.CheckAvailabilityAsync(Profile, Settings, escalated, category, Rules.Value, null, Ct);
        var booking = await business.Service.BookForIntakeAsync(Profile, Settings, escalated, category, Rules.Value, Details(Monday14), Ct);

        Assert.IsType<RefusedForSafety>(Assert.IsType<AvailabilityRefused>(availability).Reason);
        Assert.IsType<RefusedForSafety>(Assert.IsType<BookingRefused>(booking).Reason);
        Assert.Equal(0, business.Calendar.Requests);
    }

    // --- spec: "An unavailable calendar never causes a wrong booking" ---

    [Fact]
    public async Task An_unreachable_calendar_offers_nothing()
    {
        var business = NewBusiness();
        business.Calendar.Failing = true;

        await Assert.ThrowsAsync<CalendarUnavailableException>(() => MondaySlotsAsync(business));
        Assert.Equal(CalendarStatus.Connected, business.Connection.Current!.Status); // a transient failure keeps the connection
    }

    [Fact]
    public async Task Rejected_credentials_mark_the_connection_and_it_is_not_used_again()
    {
        var business = NewBusiness();
        business.Calendar.RejectingCredentials = true;

        await Assert.ThrowsAsync<CalendarAccessLostException>(() => MondaySlotsAsync(business));
        var requests = business.Calendar.Requests;
        business.Calendar.RejectingCredentials = false;
        await Assert.ThrowsAsync<CalendarAccessLostException>(() => business.Service.BookAsync(Profile, Settings, Details(Monday14), Ct));

        Assert.Equal(CalendarStatus.ReconnectNeeded, business.Connection.Current!.Status);
        Assert.Equal(requests, business.Calendar.Requests); // never asked again until reconnected
        Assert.Equal(0, await AppointmentsAsync(business.TenantId));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>An in-memory connection store for one tenant.</summary>
    // --- call-flow-fixes task 3.1: a provider the API is not configured for (design F6, run 2) ---

    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger<BusinessCalendar>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add($"{logLevel}: {formatter(state, exception)}");
    }

    [Fact]
    public async Task A_fake_connection_without_the_fake_provider_is_unavailable_logged_and_left_connected()
    {
        var connection = new InMemoryConnectionStore(new CalendarConnection(FakeCalendarProvider.ProviderName, "primary", "Business", CalendarStatus.Connected, "refresh", Now));
        var log = new ListLogger();

        await Assert.ThrowsAsync<CalendarUnavailableException>(() => new BusinessCalendar(connection, [], log).BusyUnitsAsync(Monday10, Monday14, Settings, Ct));

        Assert.Equal(CalendarStatus.Connected, connection.Current!.Status);
        var line = Assert.Single(log.Messages);
        Assert.StartsWith("Error: ", line, StringComparison.Ordinal);
        Assert.Contains("'fake' is not configured; start the API with Calendar:Provider=fake", line, StringComparison.Ordinal);

        // Configured again: the same stored connection works without reconnecting.
        Assert.NotNull(await new BusinessCalendar(connection, [new FakeCalendarProvider()]).BusyUnitsAsync(Monday10, Monday14, Settings, Ct));
    }

    [Fact]
    public async Task A_booking_with_an_unconfigured_provider_is_refused_without_writing_anything()
    {
        var business = NewBusiness();
        var context = new TenantContext();
        context.Set(business.TenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var service = new AppointmentBookingService(new DynamoScheduleStore(table, new TenantKeys(context)), new FixedTime(Now), new BusinessCalendar(business.Connection, []));

        await Assert.ThrowsAnyAsync<Exception>(() => service.CheckAvailabilityAsync(Profile, Settings, CompleteLeak().State, CompleteLeak().Category, Rules.Value, Monday, Ct));

        Assert.Equal(CalendarStatus.Connected, business.Connection.Current!.Status);
    }

    private sealed class InMemoryConnectionStore(CalendarConnection? connection) : ICalendarConnectionStore
    {
        public CalendarConnection? Current { get; private set; } = connection;

        public Task<CalendarConnection?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(CalendarConnection connection, CancellationToken cancellationToken = default)
        {
            Current = connection;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken = default)
        {
            Current = null;
            return Task.CompletedTask;
        }
    }

    /// <summary>A schedule with no bookings (the internal-only baseline).</summary>
    private sealed class NoStore : IScheduleStore
    {
        public Task<IReadOnlySet<DateTimeOffset>> GetBusyUnitsAsync(string resourceId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<DateTimeOffset>>(new HashSet<DateTimeOffset>());

        public Task<BookingOutcome> TryBookAsync(BookingRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Appointment?> GetAppointmentAsync(string appointmentId, CancellationToken cancellationToken = default) => Task.FromResult<Appointment?>(null);

        public Task ReleaseAsync(BookingRequest booking, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
