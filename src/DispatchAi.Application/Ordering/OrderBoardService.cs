using DispatchAi.Application.Conversations;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Domain.Orders;
using DispatchAi.Domain.Profiles;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Ordering;

/// <summary>An order as the kitchen screen shows it (kitchen-orders design K3): no prices hidden, allergy notes flagged.</summary>
/// <param name="PickupLocal">In the restaurant's time zone, with its offset.</param>
public sealed record KitchenOrder(
    string Id,
    string Number,
    string Status,
    long Version,
    DateTimeOffset PlacedAtUtc,
    DateTimeOffset PickupLocal,
    DateTimeOffset? AcceptedAtUtc,
    DateTimeOffset? ReadyAtUtc,
    DateTimeOffset? PickedUpAtUtc,
    DateTimeOffset? CancelledAtUtc,
    string? CancelReason,
    IReadOnlyList<LinkedOrderLine> Lines,
    long SubtotalCents,
    long TaxCents,
    long TotalCents,
    string CustomerName,
    string CustomerPhone,
    bool TextConsent,
    string ConversationId)
{
    /// <summary>The pickup time before the caller changed it on the call (pickup-change); null if never changed.</summary>
    public DateTimeOffset? PickupChangedFrom { get; init; }

    public static KitchenOrder From(PlacedOrder o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return new(o.OrderId, o.Number, o.Status, o.Version, o.PlacedAtUtc, o.PickupLocal, o.AcceptedAtUtc, o.ReadyAtUtc, o.PickedUpAtUtc,
            o.CancelledAtUtc, o.CancelReason,
            [.. o.Lines.Select(l => new LinkedOrderLine(l.ItemName, l.Quantity, [.. l.Choices.Select(c => c.OptionName)], l.Note, CallAlerts.NamesAllergy(l.Note), l.LineTotalCents))],
            o.Totals.SubtotalCents, o.Totals.TaxCents, o.Totals.TotalCents, o.CustomerName, o.CustomerPhone, o.TextConsent, o.ConversationId)
        {
            PickupChangedFrom = o.PickupChangedFrom,
        };
    }
}

/// <summary>The day's count and revenue (totals with tax), cancelled orders left out.</summary>
public sealed record OrderDaySummary(int Orders, long RevenueCents);

/// <param name="Orders">Newest first.</param>
public sealed record OrderBoard(DateOnly Date, string TimeZone, OrderDaySummary Summary, IReadOnlyList<KitchenOrder> Orders);

public abstract record OrderChange
{
    public sealed record Changed(KitchenOrder Order) : OrderChange;

    /// <summary>Changed on another screen since <c>version</c>: the order as it now is.</summary>
    public sealed record Outdated(KitchenOrder Current) : OrderChange;

    /// <param name="Reason"><c>not_allowed</c>, <c>reason_required</c> or <c>unknown_status</c>.</param>
    public sealed record Invalid(string Reason) : OrderChange;

    public sealed record NotFound : OrderChange;
}

/// <summary>
/// The kitchen's view of the restaurant's orders (kitchen-orders design K3): a day's orders and summary in the
/// restaurant's time zone, and status changes that name the version they were based on. Null or <see cref="OrderChange.NotFound"/>
/// for a business that is not a restaurant.
/// </summary>
public sealed class OrderBoardService(
    IOrderStore orders, IBusinessProfileStore profiles, TimeProvider time, ILogger<OrderBoardService> logger, OrderReadyText? readyText = null)
{
    /// <param name="date">A local date; today in the restaurant's time zone when null.</param>
    public async Task<OrderBoard?> DayAsync(DateOnly? date, CancellationToken cancellationToken = default)
    {
        if (await RestaurantZoneAsync(cancellationToken) is not { } restaurant)
        {
            return null;
        }

        var (profile, zone) = restaurant;
        var day = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
        var from = Start(day, zone);
        var list = await orders.ListAsync(from, Start(day.AddDays(1), zone), cancellationToken);
        var sold = list.Where(o => o.Status != OrderStatuses.Cancelled).ToList();
        return new OrderBoard(day, profile.TimeZone, new OrderDaySummary(sold.Count, sold.Sum(o => o.Totals.TotalCents)),
            [.. list.OrderByDescending(o => o.PlacedAtUtc).Select(KitchenOrder.From)]);
    }

    public async Task<OrderChange> ChangeAsync(string orderId, string? status, long version, string? reason, string userId, CancellationToken cancellationToken = default)
    {
        if (await RestaurantZoneAsync(cancellationToken) is null || await orders.GetAsync(orderId, cancellationToken) is not { } order)
        {
            return new OrderChange.NotFound();
        }

        if (status is null || !OrderStatuses.All.Contains(status))
        {
            return new OrderChange.Invalid("unknown_status");
        }

        if (order.Version != version)
        {
            return new OrderChange.Outdated(KitchenOrder.From(order));
        }

        var move = OrderStatuses.Move(order, status, reason, time.GetUtcNow());
        if (move is not OrderMove.Moved { Order: var moved })
        {
            return new OrderChange.Invalid(((OrderMove.Refused)move).Reason);
        }

        if (await orders.UpdateAsync(moved, version, cancellationToken) is not { } saved)
        {
            return await orders.GetAsync(orderId, cancellationToken) is { } current
                ? new OrderChange.Outdated(KitchenOrder.From(current))
                : new OrderChange.NotFound();
        }

        // Never the caller's name or number (no caller details in logs).
        logger.LogInformation("Order {Number} ({OrderId}): {From} -> {To} by {UserId}.", saved.Number, saved.OrderId, order.Status, saved.Status, userId);
        if (saved.Status == OrderStatuses.Ready && readyText is not null)
        {
            await readyText.SendAsync(saved, cancellationToken);
        }

        return new OrderChange.Changed(KitchenOrder.From(saved));
    }

    private async Task<(BusinessProfile Profile, TimeZoneInfo Zone)?> RestaurantZoneAsync(CancellationToken cancellationToken) =>
        await profiles.GetAsync(cancellationToken) is { BusinessType: BusinessType.Restaurant } profile
            ? (profile, TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone))
            : null;

    private static DateTimeOffset Start(DateOnly day, TimeZoneInfo zone) =>
        new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
}

/// <summary>Sends the "ready for pickup" text when an order becomes ready (task 2.2).</summary>
public abstract class OrderReadyText
{
    public abstract Task SendAsync(PlacedOrder order, CancellationToken cancellationToken);
}
