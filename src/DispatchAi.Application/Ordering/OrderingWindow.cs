using System.Globalization;
using DispatchAi.Domain.Profiles;

namespace DispatchAi.Application.Ordering;

/// <summary>Whether phone ordering is open at a moment (ordering-hours).</summary>
public abstract record OrderingNow
{
    /// <summary>Ordering is open; the last order is taken at <paramref name="LastOrderAt"/>.</summary>
    public sealed record Open(TimeOnly LastOrderAt) : OrderingNow;

    /// <summary>Closed now; ordering opens later the same day at <paramref name="At"/>.</summary>
    public sealed record OpensLaterToday(TimeOnly At) : OrderingNow;

    /// <summary>Closed for the rest of the day; next opening, or null when the hours have none.</summary>
    public sealed record ClosedToday(DayOfWeek? NextDay, TimeOnly? NextAt) : OrderingNow;

    /// <summary>Phone orders are switched off in the settings.</summary>
    public sealed record Off : OrderingNow;
}

/// <summary>
/// The one rule for "can a phone order be taken now" (ordering-hours): ordering runs from an opening time until the
/// closing time minus the last-order margin, on the restaurant's open days, in local time, while phone orders are on.
/// Used by the prompt (told at the start of the call), by <c>add_item</c> and by <c>place_order</c>.
/// </summary>
public static class OrderingWindow
{
    public static OrderingNow At(IReadOnlyList<BusinessHours> hours, OrderingSettings ordering, DateTime localNow)
    {
        ArgumentNullException.ThrowIfNull(hours);
        ArgumentNullException.ThrowIfNull(ordering);
        if (!ordering.AcceptingOrders)
        {
            return new OrderingNow.Off();
        }

        var margin = TimeSpan.FromMinutes(ordering.LastOrderMinutesBeforeClose);
        var now = TimeOnly.FromDateTime(localNow);
        var today = Windows(hours, localNow.DayOfWeek, margin).ToList();
        if (today.Where(w => now >= w.Opens && now <= w.LastOrder).Select(w => (TimeOnly?)w.LastOrder).FirstOrDefault() is { } lastOrder)
        {
            return new OrderingNow.Open(lastOrder);
        }

        if (today.Where(w => w.Opens > now).Select(w => (TimeOnly?)w.Opens).Min() is { } later)
        {
            return new OrderingNow.OpensLaterToday(later);
        }

        for (var ahead = 1; ahead <= 7; ahead++)
        {
            var day = (DayOfWeek)(((int)localNow.DayOfWeek + ahead) % 7);
            if (Windows(hours, day, margin).Select(w => (TimeOnly?)w.Opens).Min() is { } next)
            {
                return new OrderingNow.ClosedToday(day, next);
            }
        }

        return new OrderingNow.ClosedToday(null, null);
    }

    /// <summary>Whether items can be added now: open, or opening later today with orders ahead allowed.</summary>
    public static bool CanTakeItems(OrderingNow now, OrderingSettings ordering)
    {
        ArgumentNullException.ThrowIfNull(ordering);
        return now is OrderingNow.Open || (now is OrderingNow.OpensLaterToday && ordering.AcceptOrdersAhead);
    }

    /// <summary>The status in words for the start of a call: what the assistant must know before taking an order.</summary>
    public static string Status(OrderingNow now, OrderingSettings ordering)
    {
        ArgumentNullException.ThrowIfNull(ordering);
        return now switch
        {
            OrderingNow.Open o => $"Phone orders are OPEN right now. The last phone order today is taken at {Time(o.LastOrderAt)}.",
            OrderingNow.OpensLaterToday l when ordering.AcceptOrdersAhead =>
                $"Phone orders are CLOSED right now and open today at {Time(l.At)}, but orders ahead are taken now for pickup today from "
                + $"{Time(l.At.AddMinutes(ordering.PrepMinutes))}. Tell the caller this before taking any items.",
            _ => $"Phone orders are CLOSED right now. {Closed(now)} When the caller wants to order, tell them this first, before taking "
                + "any items, and that they are welcome to call back then. You can still answer questions about the menu.",
        };
    }

    /// <summary>What to tell a caller while ordering is closed (the tools' refusal).</summary>
    public static string Closed(OrderingNow now) => now switch
    {
        OrderingNow.OpensLaterToday l => $"Phone orders open today at {Time(l.At)}.",
        OrderingNow.ClosedToday { NextDay: { } day, NextAt: { } at } => $"Phone orders are closed for today. They open again on {day} at {Time(at)}.",
        OrderingNow.Off => "Phone orders are not being taken right now.",
        _ => "Phone orders are closed right now.",
    };

    public static string Time(TimeOnly time) => time.ToString("h:mm tt", CultureInfo.InvariantCulture);

    private static IEnumerable<(TimeOnly Opens, TimeOnly LastOrder)> Windows(IReadOnlyList<BusinessHours> hours, DayOfWeek day, TimeSpan margin) =>
        hours.Where(h => h.Day == day)
            .Select(h => (h.Opens, LastOrder: h.Closes.Add(-margin, out var wrapped), wrapped))
            .Where(w => w.wrapped == 0 && w.LastOrder >= w.Opens)
            .OrderBy(w => w.Opens)
            .Select(w => (w.Opens, w.LastOrder));
}
