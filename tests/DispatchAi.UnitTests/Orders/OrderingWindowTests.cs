using DispatchAi.Application.Ordering;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.UnitTests.Orders;

/// <summary>ordering-hours task 1.1: when a phone order can be taken (spec "Ordering follows the opening hours").</summary>
public sealed class OrderingWindowTests
{
    // Hyderabad House as the manager set it on 2026-11-17: dinner only, closed on Sunday.
    private static readonly BusinessHours[] Dinner =
    [
        .. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday }.Select(d => new BusinessHours(d, new(17, 30), new(21, 0))),
        new(DayOfWeek.Friday, new(17, 30), new(22, 0)),
        new(DayOfWeek.Saturday, new(17, 0), new(22, 0)),
    ];

    // Lunch and dinner on Tuesday.
    private static readonly BusinessHours[] Split = [new(DayOfWeek.Tuesday, new(11, 0), new(14, 0)), new(DayOfWeek.Tuesday, new(17, 0), new(21, 0))];

    private static readonly OrderingSettings On = new();

    // 2026-11-17 is a Tuesday.
    private static DateTime Tuesday(int hour, int minute) => new(2026, 11, 17, hour, minute, 0);

    [Fact] // spec "Before opening": the manager's 14:05 call
    public void Before_opening_it_opens_later_today()
    {
        var now = OrderingWindow.At(Dinner, On, Tuesday(14, 5));

        Assert.Equal(new OrderingNow.OpensLaterToday(new(17, 30)), now);
        Assert.False(OrderingWindow.CanTakeItems(now, On));
        Assert.Equal("Phone orders open today at 5:30 PM.", OrderingWindow.Closed(now));
    }

    [Theory] // spec "Open", including both edges
    [InlineData(17, 30)]
    [InlineData(18, 0)]
    [InlineData(20, 45)]
    public void Within_the_hours_it_is_open_until_the_last_order(int hour, int minute)
    {
        var now = OrderingWindow.At(Dinner, On, Tuesday(hour, minute));

        Assert.Equal(new OrderingNow.Open(new(20, 45)), now);
        Assert.True(OrderingWindow.CanTakeItems(now, On));
    }

    [Theory] // spec "Within the last-order margin" and "Closed for the day"
    [InlineData(20, 46)]
    [InlineData(21, 10)]
    public void After_the_last_order_it_is_closed_until_the_next_opening(int hour, int minute)
    {
        var now = OrderingWindow.At(Dinner, On, Tuesday(hour, minute));

        Assert.Equal(new OrderingNow.ClosedToday(DayOfWeek.Wednesday, new(17, 30)), now);
        Assert.Equal("Phone orders are closed for today. They open again on Wednesday at 5:30 PM.", OrderingWindow.Closed(now));
    }

    [Fact]
    public void A_closed_day_points_to_the_next_open_day()
    {
        var saturdayNight = new DateTime(2026, 11, 21, 22, 30, 0);

        Assert.Equal(new OrderingNow.ClosedToday(DayOfWeek.Monday, new(17, 30)), OrderingWindow.At(Dinner, On, saturdayNight)); // Sunday is closed
    }

    [Fact]
    public void Between_lunch_and_dinner_it_opens_again_at_dinner()
    {
        Assert.Equal(new OrderingNow.Open(new(13, 45)), OrderingWindow.At(Split, On, Tuesday(12, 0)));
        Assert.Equal(new OrderingNow.OpensLaterToday(new(17, 0)), OrderingWindow.At(Split, On, Tuesday(13, 50)));
        Assert.Equal(new OrderingNow.OpensLaterToday(new(11, 0)), OrderingWindow.At(Split, On, Tuesday(9, 0)));
    }

    [Fact]
    public void Switched_off_is_off_whatever_the_time()
    {
        var off = new OrderingSettings { AcceptingOrders = false };

        Assert.Equal(new OrderingNow.Off(), OrderingWindow.At(Dinner, off, Tuesday(18, 0)));
        Assert.False(OrderingWindow.CanTakeItems(new OrderingNow.Off(), off));
    }

    [Fact]
    public void No_hours_at_all_is_closed_with_no_next_opening() =>
        Assert.Equal(new OrderingNow.ClosedToday(null, null), OrderingWindow.At([], On, Tuesday(18, 0)));

    [Fact] // an interval shorter than the margin never opens for orders
    public void An_interval_shorter_than_the_margin_never_opens()
    {
        BusinessHours[] tiny = [new(DayOfWeek.Tuesday, new(18, 0), new(18, 10))];

        Assert.IsType<OrderingNow.ClosedToday>(OrderingWindow.At(tiny, On, Tuesday(18, 5)));
    }

    [Fact] // spec "Ahead allowed"
    public void Orders_ahead_allow_items_only_before_a_later_opening_today()
    {
        var ahead = new OrderingSettings { AcceptOrdersAhead = true };

        Assert.True(OrderingWindow.CanTakeItems(OrderingWindow.At(Dinner, ahead, Tuesday(14, 5)), ahead));
        Assert.False(OrderingWindow.CanTakeItems(OrderingWindow.At(Dinner, ahead, Tuesday(21, 10)), ahead)); // not for tomorrow
        Assert.Contains("orders ahead are taken now for pickup today from 5:50 PM", OrderingWindow.Status(OrderingWindow.At(Dinner, ahead, Tuesday(14, 5)), ahead), StringComparison.Ordinal);
    }

    [Fact]
    public void The_call_start_status_says_closed_and_to_tell_the_caller_first()
    {
        var status = OrderingWindow.Status(OrderingWindow.At(Dinner, On, Tuesday(14, 5)), On);

        Assert.StartsWith("Phone orders are CLOSED right now. Phone orders open today at 5:30 PM.", status, StringComparison.Ordinal);
        Assert.Contains("before taking any items", status, StringComparison.Ordinal);
        Assert.Equal("Phone orders are OPEN right now. The last phone order today is taken at 8:45 PM.", OrderingWindow.Status(OrderingWindow.At(Dinner, On, Tuesday(18, 0)), On));
    }

    // call-quality: durations the caller may say for the pickup.
    [Theory]
    [InlineData("in 30 minutes", 30)]
    [InlineData("30 min", 30)]
    [InlineData("+45", 45)]
    [InlineData("half an hour", 30)]
    [InlineData("in about half an hour", 30)]
    [InlineData("an hour", 60)]
    [InlineData("in 2 hours", 120)]
    [InlineData("an hour and a half", 90)]
    [InlineData("30", null)] // a bare number could be a time: never guessed
    [InlineData("1 30", null)]
    [InlineData("6:40 PM", null)]
    [InlineData("asap", null)]
    public void Minutes_from_now_are_read_from_what_the_caller_said(string said, int? minutes) =>
        Assert.Equal(minutes, OrderingService.MinutesFromNow(said));
}
