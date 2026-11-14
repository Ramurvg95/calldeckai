using System.Text.Json;
using DispatchAi.Domain.Orders;

namespace DispatchAi.UnitTests.Orders;

/// <summary>kitchen-orders task 1.1 (design K1): the statuses and their moves.</summary>
public sealed class OrderStatusesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 1, 0, 0, TimeSpan.Zero);

    private static PlacedOrder Order(string status = OrderStatuses.Placed) =>
        new("ord-1", "C-101", [new OrderLine("L1", "it_x", "Chicken biryani", 1, [], 1400, null)], new OrderTotals(1400, 116, 1516, 825),
            "Ram", "+12175550142", Now.AddMinutes(20), Now, "conv-1", 1, true) { Status = status };

    /// <summary>Every allowed move; any other pair is refused.</summary>
    private static readonly HashSet<(string, string)> Allowed =
    [
        (OrderStatuses.Placed, OrderStatuses.Accepted),
        (OrderStatuses.Accepted, OrderStatuses.Ready),
        (OrderStatuses.Ready, OrderStatuses.PickedUp),
        (OrderStatuses.Placed, OrderStatuses.Cancelled),
        (OrderStatuses.Accepted, OrderStatuses.Cancelled),
        (OrderStatuses.Ready, OrderStatuses.Cancelled),
    ];

    public static TheoryData<string, string> Pairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var from in OrderStatuses.All)
        {
            foreach (var to in OrderStatuses.All)
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    // spec "A step skipped": only the next step, and cancel until picked up.
    [Theory]
    [MemberData(nameof(Pairs))]
    public void Only_the_next_step_or_a_cancel_is_allowed(string from, string to) =>
        Assert.Equal(Allowed.Contains((from, to)), OrderStatuses.CanMove(from, to));

    [Theory]
    [InlineData(OrderStatuses.Accepted)]
    [InlineData(OrderStatuses.Ready)]
    [InlineData(OrderStatuses.PickedUp)]
    public void Each_step_records_its_time(string to)
    {
        var from = to switch { OrderStatuses.Accepted => OrderStatuses.Placed, OrderStatuses.Ready => OrderStatuses.Accepted, _ => OrderStatuses.Ready };

        var moved = Assert.IsType<OrderMove.Moved>(OrderStatuses.Move(Order(from), to, null, Now)).Order;

        Assert.Equal(to, moved.Status);
        Assert.Equal(Now, to switch { OrderStatuses.Accepted => moved.AcceptedAtUtc, OrderStatuses.Ready => moved.ReadyAtUtc, _ => moved.PickedUpAtUtc });
        Assert.Equal(1, moved.Version); // the store raises it when it saves
    }

    [Fact]
    public void A_cancel_needs_one_of_the_reasons()
    {
        Assert.Equal(OrderStatuses.ReasonRequired, Assert.IsType<OrderMove.Refused>(OrderStatuses.Move(Order(), OrderStatuses.Cancelled, null, Now)).Reason);
        Assert.Equal(OrderStatuses.ReasonRequired, Assert.IsType<OrderMove.Refused>(OrderStatuses.Move(Order(), OrderStatuses.Cancelled, "changed my mind", Now)).Reason);

        var cancelled = Assert.IsType<OrderMove.Moved>(OrderStatuses.Move(Order(OrderStatuses.Ready), OrderStatuses.Cancelled, "caller_cancelled", Now)).Order;

        Assert.Equal((OrderStatuses.Cancelled, "caller_cancelled", (DateTimeOffset?)Now), (cancelled.Status, cancelled.CancelReason, cancelled.CancelledAtUtc));
        Assert.Equal(["caller_cancelled", "item_unavailable", "other"], OrderStatuses.CancelReasons.Order());
    }

    [Fact]
    public void A_refused_move_says_so()
    {
        Assert.Equal(OrderStatuses.NotAllowed, Assert.IsType<OrderMove.Refused>(OrderStatuses.Move(Order(), OrderStatuses.PickedUp, null, Now)).Reason);
        Assert.Equal(OrderStatuses.NotAllowed, Assert.IsType<OrderMove.Refused>(OrderStatuses.Move(Order(OrderStatuses.PickedUp), OrderStatuses.Cancelled, "other", Now)).Reason);
    }

    [Fact]
    public void Only_new_accepted_and_ready_are_active() =>
        Assert.Equal([OrderStatuses.Placed, OrderStatuses.Accepted, OrderStatuses.Ready], OrderStatuses.All.Where(OrderStatuses.IsActive));

    // Migration plan: an order saved before statuses existed reads as version 1, placed, with no step times.
    [Fact]
    public void An_order_saved_before_statuses_reads_as_new_at_version_1()
    {
        var old = """
            {"orderId":"ord-1","number":"C-101","lines":[],"totals":{"subtotalCents":1400,"taxCents":116,"totalCents":1516,"taxRateBasisPoints":825},
             "customerName":"Ram","customerPhone":"+12175550142","pickupLocal":"2026-11-12T19:20:00-06:00","placedAtUtc":"2026-11-13T01:00:00+00:00",
             "conversationId":"conv-1","menuVersion":1,"textConsent":true,"status":"placed"}
            """;

        var order = JsonSerializer.Deserialize<PlacedOrder>(old, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal((OrderStatuses.Placed, 1L, (DateTimeOffset?)null, (string?)null), (order.Status, order.Version, order.AcceptedAtUtc, order.CancelReason));
    }
}
