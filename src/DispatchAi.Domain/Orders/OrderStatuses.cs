namespace DispatchAi.Domain.Orders;

/// <summary>The outcome of a status change: the order as it now is, or why it was refused.</summary>
public abstract record OrderMove
{
    public sealed record Moved(PlacedOrder Order) : OrderMove;

    /// <param name="Reason"><c>not_allowed</c> (not the next step) or <c>reason_required</c> (a cancel without a known reason).</param>
    public sealed record Refused(string Reason) : OrderMove;
}

/// <summary>
/// An order's statuses (kitchen-orders design K1): New (<c>placed</c>) → <c>accepted</c> → <c>ready</c> →
/// <c>picked_up</c>, one step at a time, and <c>cancelled</c> with a reason until it is picked up. Pure.
/// </summary>
public static class OrderStatuses
{
    public const string Placed = "placed";
    public const string Accepted = "accepted";
    public const string Ready = "ready";
    public const string PickedUp = "picked_up";
    public const string Cancelled = "cancelled";

    public const string NotAllowed = "not_allowed";
    public const string ReasonRequired = "reason_required";

    public static IReadOnlyList<string> All { get; } = [Placed, Accepted, Ready, PickedUp, Cancelled];

    public static IReadOnlySet<string> CancelReasons { get; } = new HashSet<string>(StringComparer.Ordinal) { "caller_cancelled", "item_unavailable", "other" };

    /// <summary>Still on the kitchen's columns: New, Accepted or Ready.</summary>
    public static bool IsActive(string status) => status is Placed or Accepted or Ready;

    /// <summary>The next step only; cancelled from any status but picked up and cancelled.</summary>
    public static bool CanMove(string from, string to) => (from, to) switch
    {
        (Placed, Accepted) or (Accepted, Ready) or (Ready, PickedUp) => true,
        (Placed or Accepted or Ready, Cancelled) => true,
        _ => false,
    };

    /// <summary>The order after the change, with the step's time; the version is raised by the store when it saves.</summary>
    public static OrderMove Move(PlacedOrder order, string to, string? reason, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (!CanMove(order.Status, to))
        {
            return new OrderMove.Refused(NotAllowed);
        }

        if (to == Cancelled && (reason is null || !CancelReasons.Contains(reason)))
        {
            return new OrderMove.Refused(ReasonRequired);
        }

        return new OrderMove.Moved(to switch
        {
            Accepted => order with { Status = to, AcceptedAtUtc = nowUtc },
            Ready => order with { Status = to, ReadyAtUtc = nowUtc },
            PickedUp => order with { Status = to, PickedUpAtUtc = nowUtc },
            _ => order with { Status = to, CancelledAtUtc = nowUtc, CancelReason = reason },
        });
    }
}
