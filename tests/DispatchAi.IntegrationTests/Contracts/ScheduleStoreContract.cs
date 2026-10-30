using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Scheduling;

namespace DispatchAi.IntegrationTests.Contracts;

/// <summary>
/// What every <see cref="IScheduleStore"/> must do, whatever the database (design D7, "exit path"). Written only
/// against the port; an implementation runs it by deriving and supplying <see cref="CreateStore"/>.
/// </summary>
public abstract class ScheduleStoreContract
{
    private const string Resource = "default";
    private static readonly SchedulingSettings Settings = SchedulingSettings.Default; // 2 h slots, 30 min units

    /// <summary>A store acting for <paramref name="tenantId"/>. Each test uses fresh tenant ids.</summary>
    protected abstract IScheduleStore CreateStore(string tenantId);

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewTenant() => $"t-{Guid.NewGuid():N}";

    private static readonly DateTimeOffset Day = new(2027, 1, 4, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute = 0) => Day.AddHours(hour).AddMinutes(minute);

    private static BookingRequest Request(DateTimeOffset start, TimeSpan? length = null)
    {
        var slotLength = length ?? Settings.SlotLength;
        var appointment = new Appointment(Guid.NewGuid().ToString("N"), Resource, start, start + slotLength,
            "Pat Caller", "+15555550123", "1 Main St 62701", "conv-1", AppointmentStatus.Confirmed, Day);
        return new BookingRequest(appointment, [.. SlotCalculator.Units(start, Settings with { SlotLength = slotLength })]);
    }

    [Fact]
    public async Task Booked_appointment_can_be_read_back()
    {
        var store = CreateStore(NewTenant());
        var request = Request(At(14));

        Assert.IsType<Booked>(await store.TryBookAsync(request, Ct));

        Assert.Equal(request.Appointment, await store.GetAppointmentAsync(request.Appointment.Id, Ct));
    }

    [Fact]
    public async Task Unknown_appointment_is_null() =>
        Assert.Null(await CreateStore(NewTenant()).GetAppointmentAsync("no-such-appointment", Ct));

    [Fact]
    public async Task Booking_makes_its_units_busy_within_the_requested_range_only()
    {
        var store = CreateStore(NewTenant());
        await store.TryBookAsync(Request(At(14)), Ct);

        Assert.Equal([At(14), At(14, 30), At(15), At(15, 30)], (await store.GetBusyUnitsAsync(Resource, Day, Day.AddDays(1), Ct)).Order());
        Assert.Equal([At(15), At(15, 30)], (await store.GetBusyUnitsAsync(Resource, At(15), At(16), Ct)).Order());
        Assert.Empty(await store.GetBusyUnitsAsync(Resource, At(16), At(17), Ct));
    }

    [Fact]
    public async Task Busy_units_are_per_resource()
    {
        var store = CreateStore(NewTenant());
        await store.TryBookAsync(Request(At(14)), Ct);

        Assert.Empty(await store.GetBusyUnitsAsync("another-resource", Day, Day.AddDays(1), Ct));
    }

    [Fact]
    public async Task Overlapping_booking_is_slot_taken_and_changes_nothing()
    {
        var store = CreateStore(NewTenant());
        await store.TryBookAsync(Request(At(14)), Ct);
        var overlapping = Request(At(15), TimeSpan.FromHours(1));

        Assert.IsType<SlotTaken>(await store.TryBookAsync(overlapping, Ct));

        Assert.Null(await store.GetAppointmentAsync(overlapping.Appointment.Id, Ct));
        Assert.Equal(4, (await store.GetBusyUnitsAsync(Resource, Day, Day.AddDays(1), Ct)).Count);
    }

    [Fact]
    public async Task Same_slot_twice_is_slot_taken() =>
        Assert.IsType<SlotTaken>(await BookTwice(CreateStore(NewTenant()), At(10)));

    [Fact]
    public async Task Adjacent_bookings_both_succeed()
    {
        var store = CreateStore(NewTenant());

        Assert.IsType<Booked>(await store.TryBookAsync(Request(At(10)), Ct));
        Assert.IsType<Booked>(await store.TryBookAsync(Request(At(12)), Ct));
    }

    [Fact]
    public async Task Concurrent_bookings_for_one_slot_have_exactly_one_winner()
    {
        var store = CreateStore(NewTenant());

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => store.TryBookAsync(Request(At(9)), Ct), Ct)));

        Assert.Single(outcomes.OfType<Booked>());
        Assert.Equal(4, (await store.GetBusyUnitsAsync(Resource, Day, Day.AddDays(1), Ct)).Count);
    }

    [Fact]
    public async Task Tenants_do_not_see_or_block_each_other()
    {
        var storeA = CreateStore(NewTenant());
        var storeB = CreateStore(NewTenant());
        var bookedByB = Request(At(14));
        await storeB.TryBookAsync(bookedByB, Ct);

        Assert.Empty(await storeA.GetBusyUnitsAsync(Resource, Day, Day.AddDays(1), Ct));
        Assert.Null(await storeA.GetAppointmentAsync(bookedByB.Appointment.Id, Ct));
        Assert.IsType<Booked>(await storeA.TryBookAsync(Request(At(14)), Ct));
    }

    private static async Task<BookingOutcome> BookTwice(IScheduleStore store, DateTimeOffset start)
    {
        await store.TryBookAsync(Request(start), Ct);
        return await store.TryBookAsync(Request(start), Ct);
    }
}
