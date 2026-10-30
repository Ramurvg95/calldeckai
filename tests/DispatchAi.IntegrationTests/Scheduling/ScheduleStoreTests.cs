using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Scheduling;

/// <summary>scheduling spec against DynamoDB Local: conflict-free booking through slot claims (AP6, AP7).</summary>
public sealed class ScheduleStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private const string Resource = "default";
    private static readonly SchedulingSettings Settings = SchedulingSettings.Default; // 2 h slots, 30 min units

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DynamoScheduleStore StoreFor(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        return new DynamoScheduleStore(table, new TenantKeys(context));
    }

    // Each test books on its own day, because tests in a class share one table.
    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static BookingRequest Request(DateTimeOffset start, TimeSpan? length = null, string? id = null)
    {
        var slotLength = length ?? Settings.SlotLength;
        var appointment = new Appointment(id ?? Guid.NewGuid().ToString("N"), Resource, start, start + slotLength,
            "Pat Caller", "+15555550123", "1 Main St, Springfield 62701", "conv-1", AppointmentStatus.Confirmed, At(1, 0));
        return new BookingRequest(appointment, [.. SlotCalculator.Units(start, Settings with { SlotLength = slotLength })]);
    }

    private async Task<int> CountAsync(string pkPrefixOrExact, string skPrefix)
    {
        var scan = await fixture.Client.ScanAsync(new ScanRequest { TableName = fixture.TableName }, Ct);
        return scan.Items.Count(i => i["PK"].S.StartsWith(pkPrefixOrExact, StringComparison.Ordinal) && i["SK"].S.StartsWith(skPrefix, StringComparison.Ordinal));
    }

    // --- a successful booking ---

    [Fact]
    public async Task Successful_booking_stores_a_confirmed_appointment_and_claims_its_units()
    {
        var store = StoreFor("tenant-book");
        var request = Request(At(2, 20));

        var outcome = await store.TryBookAsync(request, Ct);

        var booked = Assert.IsType<Booked>(outcome);
        var stored = await store.GetAppointmentAsync(booked.Appointment.Id, Ct);
        Assert.Equal(request.Appointment, stored);
        Assert.Equal(AppointmentStatus.Confirmed, stored!.Status);

        var busy = await store.GetBusyUnitsAsync(Resource, At(2, 0), At(3, 0), Ct);
        Assert.Equal([At(2, 20), At(2, 20, 30), At(2, 21), At(2, 21, 30)], busy.Order());
    }

    [Fact]
    public async Task Booked_slot_is_no_longer_offered_by_the_calculator()
    {
        var store = StoreFor("tenant-offer");
        await store.TryBookAsync(Request(At(3, 16)), Ct); // 10:00–12:00 in Chicago (UTC-6)

        var busy = await store.GetBusyUnitsAsync(Resource, At(3, 0), At(4, 0), Ct);
        var availability = SlotCalculator.ForDay("America/Chicago", [new BusinessHours(DayOfWeek.Thursday, new(8, 0), new(17, 0))],
            Settings with { MaxResults = 10 }, new DateOnly(2026, 12, 3), busy, At(1, 0));

        Assert.DoesNotContain(availability.Slots, s => s.StartUtc == At(3, 16));
        Assert.Equal(["08:00", "12:00", "14:00"], availability.Slots.Select(s => s.StartLocal.ToString("HH:mm")));
    }

    // --- overlapping lengths are rejected ---

    [Fact]
    public async Task Overlapping_appointment_of_a_different_length_is_slot_taken_and_writes_nothing()
    {
        var store = StoreFor("tenant-overlap");
        Assert.IsType<Booked>(await store.TryBookAsync(Request(At(4, 14)), Ct)); // 14:00–16:00

        var overlapping = Request(At(4, 15), TimeSpan.FromHours(1));              // 15:00–16:00
        var outcome = await store.TryBookAsync(overlapping, Ct);

        Assert.IsType<SlotTaken>(outcome);
        Assert.Null(await store.GetAppointmentAsync(overlapping.Appointment.Id, Ct));
        Assert.Equal(4, (await store.GetBusyUnitsAsync(Resource, At(4, 0), At(5, 0), Ct)).Count);
    }

    [Fact]
    public async Task Adjacent_appointments_do_not_conflict()
    {
        var store = StoreFor("tenant-adjacent");

        Assert.IsType<Booked>(await store.TryBookAsync(Request(At(5, 14)), Ct)); // 14:00–16:00
        Assert.IsType<Booked>(await store.TryBookAsync(Request(At(5, 16)), Ct)); // 16:00–18:00
    }

    // --- N parallel bookings for the same slot produce exactly one success ---

    [Fact]
    public async Task Parallel_bookings_for_the_same_slot_produce_exactly_one_success()
    {
        const int attempts = 10;
        var store = StoreFor("tenant-race");
        var requests = Enumerable.Range(0, attempts).Select(_ => Request(At(6, 14))).ToList();

        var outcomes = await Task.WhenAll(requests.Select(r => Task.Run(() => store.TryBookAsync(r, Ct), Ct)));

        Assert.Single(outcomes.OfType<Booked>());
        Assert.Equal(attempts - 1, outcomes.OfType<SlotTaken>().Count());

        // No partial state from the losers: one appointment, exactly its four claims.
        var winner = outcomes.OfType<Booked>().Single().Appointment.Id;
        foreach (var request in requests.Where(r => r.Appointment.Id != winner))
        {
            Assert.Null(await store.GetAppointmentAsync(request.Appointment.Id, Ct));
        }

        Assert.Equal(4, (await store.GetBusyUnitsAsync(Resource, At(6, 0), At(7, 0), Ct)).Count);
    }

    [Fact]
    public async Task Parallel_overlapping_bookings_of_different_lengths_never_both_succeed()
    {
        var store = StoreFor("tenant-race-overlap");

        for (var round = 0; round < 5; round++)
        {
            var day = 10 + round;
            var outcomes = await Task.WhenAll(
                Task.Run(() => store.TryBookAsync(Request(At(day, 14)), Ct), Ct),                         // 14:00–16:00
                Task.Run(() => store.TryBookAsync(Request(At(day, 15), TimeSpan.FromHours(1)), Ct), Ct)); // 15:00–16:00

            Assert.Single(outcomes.OfType<Booked>());
        }
    }

    // --- another tenant's appointment does not block ---

    [Fact]
    public async Task Another_tenants_appointment_does_not_block()
    {
        Assert.IsType<Booked>(await StoreFor("tenant-b-sched").TryBookAsync(Request(At(7, 14)), Ct));

        var storeA = StoreFor("tenant-a-sched");
        Assert.Empty(await storeA.GetBusyUnitsAsync(Resource, At(7, 0), At(8, 0), Ct));
        Assert.IsType<Booked>(await storeA.TryBookAsync(Request(At(7, 14)), Ct));
    }

    [Fact]
    public async Task Another_tenants_appointment_cannot_be_read()
    {
        var booked = Assert.IsType<Booked>(await StoreFor("tenant-b-read").TryBookAsync(Request(At(8, 14)), Ct));

        Assert.Null(await StoreFor("tenant-a-read").GetAppointmentAsync(booked.Appointment.Id, Ct));
    }

    // --- busy-unit query ---

    [Fact]
    public async Task Busy_units_are_limited_to_the_requested_range()
    {
        var store = StoreFor("tenant-range");
        await store.TryBookAsync(Request(At(9, 22)), Ct); // 22:00–24:00, ends at the next day's midnight

        var busy = await store.GetBusyUnitsAsync(Resource, At(9, 23), At(10, 0), Ct);

        Assert.Equal([At(9, 23), At(9, 23, 30)], busy.Order());
    }

    [Fact]
    public async Task Units_outside_the_appointment_are_rejected_before_writing()
    {
        var request = Request(At(16, 14));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            StoreFor("tenant-invalid").TryBookAsync(request with { Units = [At(16, 18)] }, Ct));

        Assert.Equal(0, await CountAsync("T#tenant-invalid", ""));
    }
}
