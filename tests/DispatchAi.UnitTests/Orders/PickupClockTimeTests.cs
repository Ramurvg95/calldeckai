using DispatchAi.Application.Ordering;

namespace DispatchAi.UnitTests.Orders;

/// <summary>pickup-times: clock times as callers say them and transcribers write them.</summary>
public sealed class PickupClockTimeTests
{
    private static readonly TimeOnly FiveFiftyPm = new(17, 50);

    [Theory]
    [InlineData("6:30", 18, 30)] // the real call: before opening, "6 30" meant the evening
    [InlineData("6 30", 18, 30)]
    [InlineData("630", 18, 30)]
    [InlineData("6.30", 18, 30)]
    [InlineData("6:30 PM", 18, 30)]
    [InlineData("6:30pm", 18, 30)]
    [InlineData("6:30 p.m.", 18, 30)]
    [InlineData("6 30 PM", 18, 30)]
    [InlineData("7 pm", 19, 0)]
    [InlineData("18:30", 18, 30)]
    [InlineData("12:15 pm", 12, 15)]
    [InlineData("12:15 am", 0, 15)]
    [InlineData("12:30", 12, 30)] // noon: no evening reading
    [InlineData("6:30 am", 6, 30)] // said as morning: kept, and refused later as too early
    public void Clock_times_are_read_as_callers_mean_them(string said, int hour, int minute) =>
        Assert.Equal(new TimeOnly(hour, minute), OrderingService.ClockTime(said, FiveFiftyPm));

    [Fact]
    public void A_morning_time_still_ahead_stays_in_the_morning() =>
        Assert.Equal(new TimeOnly(11, 30), OrderingService.ClockTime("11:30", new TimeOnly(11, 0)));

    [Theory]
    [InlineData("")]
    [InlineData("asap")]
    [InlineData("6")] // too vague
    [InlineData("45")]
    [InlineData("6:75")]
    [InlineData("25:00")]
    [InlineData("13 pm")]
    [InlineData("tomorrow at 6")]
    [InlineData("in 30 minutes")]
    public void Anything_else_is_not_a_clock_time(string said) => Assert.Null(OrderingService.ClockTime(said, FiveFiftyPm));
}
