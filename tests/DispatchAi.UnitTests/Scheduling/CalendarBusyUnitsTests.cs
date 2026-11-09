using DispatchAi.Domain.Scheduling;

namespace DispatchAi.UnitTests.Scheduling;

/// <summary>Calendar task 2.1: a calendar busy period becomes every booking unit it overlaps (design C2).</summary>
public sealed class CalendarBusyUnitsTests
{
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);

    private static DateTimeOffset Utc(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void An_aligned_period_covers_exactly_its_units()
    {
        Assert.Equal([Utc(11, 9, 16, 0), Utc(11, 9, 16, 30)], SlotCalculator.UnitsCovering(Utc(11, 9, 16, 0), Utc(11, 9, 17, 0), HalfHour));
    }

    [Fact]
    public void A_period_that_only_partly_overlaps_a_unit_still_blocks_it()
    {
        // 16:10–16:40 touches the 16:00 and the 16:30 units.
        Assert.Equal([Utc(11, 9, 16, 0), Utc(11, 9, 16, 30)], SlotCalculator.UnitsCovering(Utc(11, 9, 16, 10), Utc(11, 9, 16, 40), HalfHour));
    }

    [Fact]
    public void The_end_is_exclusive()
    {
        // Ending exactly at 17:00 does not block the 17:00 unit.
        Assert.DoesNotContain(Utc(11, 9, 17, 0), SlotCalculator.UnitsCovering(Utc(11, 9, 16, 0), Utc(11, 9, 17, 0), HalfHour));
    }

    [Fact]
    public void A_period_given_in_local_time_is_aligned_in_utc()
    {
        var local = new DateTimeOffset(2026, 11, 9, 10, 15, 0, TimeSpan.FromHours(-6)); // 10:15 CST = 16:15 UTC

        Assert.Equal([Utc(11, 9, 16, 0)], SlotCalculator.UnitsCovering(local, local.AddMinutes(10), HalfHour));
    }

    [Fact]
    public void A_period_across_a_daylight_saving_change_keeps_its_real_length()
    {
        // US clocks fell back at 2026-11-01 02:00 CDT (07:00 UTC). 00:30 CDT to 02:30 CST is three real hours.
        var start = new DateTimeOffset(2026, 11, 1, 0, 30, 0, TimeSpan.FromHours(-5));
        var end = new DateTimeOffset(2026, 11, 1, 2, 30, 0, TimeSpan.FromHours(-6));

        var units = SlotCalculator.UnitsCovering(start, end, HalfHour).ToList();

        Assert.Equal(6, units.Count);
        Assert.Equal((Utc(11, 1, 5, 30), Utc(11, 1, 8, 0)), (units[0], units[^1]));
    }

    [Fact]
    public void An_empty_period_covers_nothing()
    {
        Assert.Empty(SlotCalculator.UnitsCovering(Utc(11, 9, 16, 0), Utc(11, 9, 16, 0), HalfHour));
    }
}
