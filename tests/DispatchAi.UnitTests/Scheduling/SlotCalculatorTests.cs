using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Scheduling;

namespace DispatchAi.UnitTests.Scheduling;

/// <summary>scheduling spec: availability from business hours, time zone, lead time, horizon and bookings.</summary>
public sealed class SlotCalculatorTests
{
    private const string Chicago = "America/Chicago";
    private const string NewYork = "America/New_York";

    // Monday 2 November 2026 (Chicago is on CST, UTC-6, that day).
    private static readonly DateOnly Monday = new(2026, 11, 2);

    // The Friday before, 15:00 Chicago time: well outside the lead time.
    private static readonly DateTimeOffset FridayAfternoon = new(2026, 10, 30, 15, 0, 0, TimeSpan.FromHours(-5));

    private static readonly IReadOnlySet<DateTimeOffset> NoBookings = new HashSet<DateTimeOffset>();

    private static readonly BusinessHours[] MondayEightToFive = [new(DayOfWeek.Monday, new(8, 0), new(17, 0))];

    private static SchedulingSettings Settings(int slotHours = 2, int maxResults = 3) =>
        SchedulingSettings.Default with { SlotLength = TimeSpan.FromHours(slotHours), MaxResults = maxResults };

    private static string[] LocalStarts(IEnumerable<Slot> slots) => [.. slots.Select(s => s.StartLocal.ToString("HH:mm"))];

    private static HashSet<DateTimeOffset> Booked(string timeZone, DateOnly day, TimeOnly from, TimeOnly to, int unitMinutes = 30)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var units = new HashSet<DateTimeOffset>();
        for (var unit = SlotCalculator.ToUtc(day, from, zone); unit < SlotCalculator.ToUtc(day, to, zone); unit = unit.AddMinutes(unitMinutes))
        {
            units.Add(unit);
        }

        return units;
    }

    // --- spec: "Slots respect business hours and time zone" ---

    [Fact]
    public void Slots_respect_business_hours_and_time_zone()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Chicago);

        var slots = SlotCalculator.FreeSlots(zone, MondayEightToFive, Settings(), Monday, NoBookings, FridayAfternoon).ToList();

        Assert.Equal(["08:00", "10:00", "12:00", "14:00"], LocalStarts(slots));
        Assert.All(slots, s => Assert.True(TimeZoneInfo.ConvertTime(s.EndUtc, zone).TimeOfDay <= new TimeSpan(17, 0, 0)));
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 14, 0, 0, TimeSpan.Zero), slots[0].StartUtc); // 08:00 CST = 14:00Z
        Assert.All(slots, s => Assert.Equal(TimeSpan.Zero, s.StartUtc.Offset));
    }

    [Fact]
    public void Availability_for_the_day_returns_those_slots_up_to_the_limit() =>
        Assert.Equal(["08:00", "10:00", "12:00", "14:00"],
            LocalStarts(SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(maxResults: 10), Monday, NoBookings, FridayAfternoon).Slots));

    // --- spec: "Booked slot is not offered" ---

    [Fact]
    public void Booked_slot_is_not_offered()
    {
        var booked = Booked(Chicago, Monday, new(10, 0), new(12, 0));

        var result = SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday, booked, FridayAfternoon);

        Assert.Equal(["08:00", "12:00", "14:00"], LocalStarts(result.Slots));
    }

    [Fact]
    public void Slot_after_an_unaligned_booking_starts_when_the_booking_ends()
    {
        // 09:00–11:00 blocks both 08:00 and 10:00; the next free slot starts at 11:00, not 12:00.
        var booked = Booked(Chicago, Monday, new(9, 0), new(11, 0));

        Assert.Equal(["11:00", "13:00", "15:00"],
            LocalStarts(SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday, booked, FridayAfternoon).Slots));
    }

    [Fact]
    public void Fully_booked_day_says_so()
    {
        var booked = Booked(Chicago, Monday, new(8, 0), new(17, 0));

        var result = SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday, booked, FridayAfternoon);

        Assert.Equal((AvailabilityStatus.FullyBooked, 0), (result.Status, result.Slots.Count));
    }

    // --- spec: "Closed day" ---

    [Fact]
    public void Closed_day_returns_no_slots_and_says_closed()
    {
        var result = SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday.AddDays(1), NoBookings, FridayAfternoon);

        Assert.Equal((AvailabilityStatus.Closed, 0), (result.Status, result.Slots.Count));
    }

    // --- spec: "Many free slots" ---

    [Fact]
    public void Many_free_slots_return_exactly_three_earliest_first()
    {
        BusinessHours[] sevenToFive = [new(DayOfWeek.Monday, new(7, 0), new(17, 0))];

        Assert.Equal(10, SlotCalculator.FreeSlots(TimeZoneInfo.FindSystemTimeZoneById(Chicago), sevenToFive, Settings(1), Monday, NoBookings, FridayAfternoon).Count());

        var result = SlotCalculator.ForDay(Chicago, sevenToFive, Settings(1), Monday, NoBookings, FridayAfternoon);
        Assert.Equal(["07:00", "08:00", "09:00"], LocalStarts(result.Slots));
    }

    // --- spec: "Daylight-saving transition" (America/New_York) ---

    private static readonly DateOnly SpringForward = new(2026, 3, 8); // 02:00 EST -> 03:00 EDT
    private static readonly DateOnly FallBack = new(2026, 11, 1);     // 02:00 EDT -> 01:00 EST

    private static readonly DateTimeOffset WeekBefore = new(2026, 2, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Spring_forward_day_keeps_local_wall_clock_times_and_stores_utc()
    {
        BusinessHours[] sunday = [new(DayOfWeek.Sunday, new(8, 0), new(17, 0))];

        var slots = SlotCalculator.FreeSlots(TimeZoneInfo.FindSystemTimeZoneById(NewYork), sunday, Settings(), SpringForward, NoBookings, WeekBefore).ToList();

        Assert.Equal(["08:00", "10:00", "12:00", "14:00"], LocalStarts(slots));
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.Zero), slots[0].StartUtc); // 08:00 EDT = 12:00Z
        Assert.All(slots, s => Assert.Equal(TimeSpan.FromHours(-4), s.StartLocal.Offset));
    }

    [Fact]
    public void Fall_back_day_keeps_local_wall_clock_times_and_stores_utc()
    {
        BusinessHours[] sunday = [new(DayOfWeek.Sunday, new(8, 0), new(17, 0))];
        var now = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

        var slots = SlotCalculator.FreeSlots(TimeZoneInfo.FindSystemTimeZoneById(NewYork), sunday, Settings(), FallBack, NoBookings, now).ToList();

        Assert.Equal(["08:00", "10:00", "12:00", "14:00"], LocalStarts(slots));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 13, 0, 0, TimeSpan.Zero), slots[0].StartUtc); // 08:00 EST = 13:00Z
    }

    [Fact]
    public void Hours_across_the_spring_forward_skip_the_missing_hour()
    {
        // Open midnight to 06:00 on the change day: 02:00–03:00 does not exist locally.
        BusinessHours[] night = [new(DayOfWeek.Sunday, new(0, 0), new(6, 0))];

        var slots = SlotCalculator.FreeSlots(TimeZoneInfo.FindSystemTimeZoneById(NewYork), night, Settings(1), SpringForward, NoBookings, WeekBefore).ToList();

        Assert.Equal(["00:00", "01:00", "03:00", "04:00", "05:00"], LocalStarts(slots));
        Assert.All(slots, s => Assert.Equal(TimeSpan.FromHours(1), s.EndUtc - s.StartUtc)); // real one-hour slots
    }

    [Fact]
    public void Hours_across_the_fall_back_include_the_repeated_hour_with_distinct_utc_times()
    {
        BusinessHours[] night = [new(DayOfWeek.Sunday, new(0, 0), new(4, 0))];
        var now = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

        var slots = SlotCalculator.FreeSlots(TimeZoneInfo.FindSystemTimeZoneById(NewYork), night, Settings(1), FallBack, NoBookings, now).ToList();

        Assert.Equal(["00:00", "01:00", "01:00", "02:00", "03:00"], LocalStarts(slots));
        Assert.Equal(5, slots.Select(s => s.StartUtc).Distinct().Count());
        Assert.Equal([TimeSpan.FromHours(-4), TimeSpan.FromHours(-5)], slots.Skip(1).Take(2).Select(s => s.StartLocal.Offset));
    }

    [Fact]
    public void Local_time_inside_the_spring_gap_moves_forward() =>
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), // 03:00 EDT
            SlotCalculator.ToUtc(SpringForward, new(2, 30), TimeZoneInfo.FindSystemTimeZoneById(NewYork)));

    // --- lead time, horizon, alignment ---

    [Fact]
    public void Slots_start_at_least_the_lead_time_from_now()
    {
        var mondayMorning = new DateTimeOffset(2026, 11, 2, 9, 15, 0, TimeSpan.FromHours(-6)); // 09:15 CST, lead 2 h

        var result = SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday, NoBookings, mondayMorning);

        // Earliest 11:15, aligned up to 11:30.
        Assert.Equal(["11:30", "13:30"], LocalStarts(result.Slots));
    }

    [Fact]
    public void Days_in_the_past_or_beyond_the_horizon_are_outside_it()
    {
        Assert.Equal(AvailabilityStatus.OutsideHorizon,
            SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday.AddDays(-7), NoBookings, FridayAfternoon).Status);
        Assert.Equal(AvailabilityStatus.OutsideHorizon,
            SlotCalculator.ForDay(Chicago, MondayEightToFive, Settings(), Monday.AddDays(21), NoBookings, FridayAfternoon).Status);
    }

    [Fact]
    public void Unaligned_opening_time_starts_at_the_next_aligned_step()
    {
        BusinessHours[] quarterPast = [new(DayOfWeek.Monday, new(8, 15), new(12, 0))];

        Assert.Equal(["08:30"], LocalStarts(SlotCalculator.ForDay(Chicago, quarterPast, Settings(), Monday, NoBookings, FridayAfternoon).Slots).Take(1));
    }

    [Fact]
    public void Lunch_break_splits_the_day()
    {
        BusinessHours[] split = [new(DayOfWeek.Monday, new(8, 0), new(12, 0)), new(DayOfWeek.Monday, new(13, 0), new(17, 0))];

        Assert.Equal(["08:00", "10:00", "13:00", "15:00"],
            LocalStarts(SlotCalculator.ForDay(Chicago, split, Settings(maxResults: 10), Monday, NoBookings, FridayAfternoon).Slots));
    }

    [Fact]
    public void Next_skips_closed_days_and_stops_at_the_limit()
    {
        var result = SlotCalculator.Next(Chicago, MondayEightToFive, Settings(), NoBookings, FridayAfternoon);

        Assert.Equal(AvailabilityStatus.Available, result.Status);
        Assert.Equal(["Monday, November 2 at 8 AM", "Monday, November 2 at 10 AM", "Monday, November 2 at 12 PM"],
            result.Slots.Select(s => s.Spoken));
    }

    // --- bookability, units and speech ---

    private static DateTimeOffset MondayLocal(int hour, int minute = 0) => new(2026, 11, 2, hour, minute, 0, TimeSpan.FromHours(-6));

    [Theory]
    [InlineData(14, 0, true)]
    [InlineData(11, 0, true)]   // free and aligned, though not one of the packed offers
    [InlineData(15, 0, true)]   // ends exactly at closing
    [InlineData(16, 0, false)]  // would end after closing
    [InlineData(3, 0, false)]   // before opening
    [InlineData(14, 10, false)] // not aligned to the granularity
    public void Bookable_slots_are_aligned_inside_hours_and_free(int hour, int minute, bool expected) =>
        Assert.Equal(expected, SlotCalculator.IsBookable(Chicago, MondayEightToFive, Settings(), MondayLocal(hour, minute), NoBookings, FridayAfternoon));

    [Fact]
    public void Overlapping_a_booking_is_not_bookable()
    {
        var booked = Booked(Chicago, Monday, new(14, 0), new(16, 0));

        Assert.False(SlotCalculator.IsBookable(Chicago, MondayEightToFive, Settings(1), MondayLocal(15), booked, FridayAfternoon));
    }

    [Fact]
    public void A_slot_claims_one_unit_per_granularity_step_in_utc() =>
        Assert.Equal(
            ["14:00", "14:30", "15:00", "15:30"],
            SlotCalculator.Units(new DateTimeOffset(2026, 11, 2, 14, 0, 0, TimeSpan.Zero), Settings()).Select(u => u.UtcDateTime.ToString("HH:mm")));

    [Theory]
    [InlineData(14, 0, "Monday, November 2 at 2 PM")]
    [InlineData(14, 30, "Monday, November 2 at 2:30 PM")]
    [InlineData(9, 0, "Monday, November 2 at 9 AM")]
    public void Slots_are_spoken_in_local_time(int hour, int minute, string expected) =>
        Assert.Equal(expected, SlotCalculator.Spoken(MondayLocal(hour, minute)));

    [Theory]
    [InlineData(45, 30, 2, 14)]  // slot not a whole number of steps
    [InlineData(60, 7, 2, 14)]   // granularity does not divide a day
    [InlineData(60, 30, 24, 1)]  // horizon shorter than lead time
    public void Invalid_settings_are_rejected(int slotMinutes, int granularityMinutes, int leadHours, int horizonDays)
    {
        var settings = new SchedulingSettings(TimeSpan.FromMinutes(slotMinutes), TimeSpan.FromMinutes(granularityMinutes),
            TimeSpan.FromHours(leadHours), TimeSpan.FromDays(horizonDays), 3);

        Assert.NotEmpty(settings.Validate());
        Assert.Throws<ArgumentException>(() => SlotCalculator.ForDay(Chicago, MondayEightToFive, settings, Monday, NoBookings, FridayAfternoon));
    }

    [Fact]
    public void Default_settings_are_valid() => Assert.Empty(SchedulingSettings.Default.Validate());
}
