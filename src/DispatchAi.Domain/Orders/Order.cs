using System.Globalization;

namespace DispatchAi.Domain.Orders;

/// <summary>A chosen option, with its name and price change as they were when chosen.</summary>
public sealed record OrderChoice(string GroupId, string GroupName, string OptionId, string OptionName, long PriceDeltaCents);

/// <summary>
/// One line of an order (phone-ordering design P3): an item from the call's menu version, its choices and a note, and
/// its unit price as the server worked it out. Names and prices are kept, so the order still reads correctly after the
/// menu changes.
/// </summary>
/// <param name="LineId">"L1", "L2"…: how the assistant names the line to change or remove it.</param>
public sealed record OrderLine(string LineId, string ItemId, string ItemName, int Quantity, IReadOnlyList<OrderChoice> Choices, long ItemPriceCents, string? Note)
{
    public long UnitPriceCents => ItemPriceCents + Choices.Sum(c => c.PriceDeltaCents);

    public long LineTotalCents => UnitPriceCents * Quantity;
}

public sealed record OrderTotals(long SubtotalCents, long TaxCents, long TotalCents, int TaxRateBasisPoints);

/// <summary>Order prices (phone-ordering design P4): whole cents only, never floating point.</summary>
public static class OrderPricing
{
    public static OrderTotals Totals(IEnumerable<OrderLine> lines, int taxRateBasisPoints)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var subtotal = lines.Sum(l => l.LineTotalCents);
        var tax = Tax(subtotal, taxRateBasisPoints);
        return new OrderTotals(subtotal, tax, subtotal + tax, taxRateBasisPoints);
    }

    /// <summary>The rate on the subtotal, rounded half up to the cent: 321.75 cents is 322, 0.5 is 1.</summary>
    public static long Tax(long subtotalCents, int taxRateBasisPoints)
    {
        if (subtotalCents < 0 || taxRateBasisPoints < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(subtotalCents), "Subtotal and tax rate cannot be negative.");
        }

        return ((subtotalCents * taxRateBasisPoints) + 5_000) / 10_000;
    }

    /// <summary>"$42.22", as the assistant says it and the email shows it.</summary>
    public static string Money(long cents) => (cents / 100m).ToString("$#,0.00", CultureInfo.InvariantCulture);

    /// <summary>"8.25%".</summary>
    public static string Rate(int basisPoints) => (basisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture) + "%";
}

/// <summary>
/// A placed phone order (phone-ordering design P5): a snapshot of what was agreed, so it still reads correctly when the
/// menu changes. Pickup only, paid at pickup.
/// </summary>
/// <param name="Number">The confirmation number for the day, such as K-104.</param>
/// <param name="PickupLocal">In the restaurant's time zone.</param>
public sealed record PlacedOrder(
    string OrderId,
    string Number,
    IReadOnlyList<OrderLine> Lines,
    OrderTotals Totals,
    string CustomerName,
    string CustomerPhone,
    DateTimeOffset PickupLocal,
    DateTimeOffset PlacedAtUtc,
    string ConversationId,
    long MenuVersion,
    bool TextConsent)
{
    /// <summary>One of <see cref="OrderStatuses"/>; a new order is <c>placed</c> (shown as New).</summary>
    public string Status { get; init; } = OrderStatuses.Placed;

    /// <summary>Raised by each status change, so two screens cannot overwrite each other (kitchen-orders K1). Orders saved
    /// before statuses existed read as 1.</summary>
    public long Version { get; init; } = 1;

    public DateTimeOffset? AcceptedAtUtc { get; init; }

    public DateTimeOffset? ReadyAtUtc { get; init; }

    public DateTimeOffset? PickedUpAtUtc { get; init; }

    public DateTimeOffset? CancelledAtUtc { get; init; }

    /// <summary>One of <see cref="OrderStatuses.CancelReasons"/> when cancelled.</summary>
    public string? CancelReason { get; init; }

    /// <summary>The pickup time before the caller changed it on the call (pickup-change), in the restaurant's time zone.</summary>
    public DateTimeOffset? PickupChangedFrom { get; init; }

    /// <summary>When the caller changed the pickup time; set once per order (pickup-change).</summary>
    public DateTimeOffset? PickupChangedAtUtc { get; init; }
}

/// <summary>Confirmation numbers (design P5): a letter that changes every day and a count from 101.</summary>
public static class OrderNumbers
{
    public static string For(DateOnly localDate, long sequence) => $"{(char)('A' + (localDate.DayOfYear % 26))}-{100 + sequence}";

    /// <summary>"K-104" as the assistant should say it: "K, one zero four".</summary>
    public static string Spoken(string number)
    {
        string[] digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
        var parts = number.Split('-');
        return parts.Length == 2 && parts[1].All(char.IsAsciiDigit)
            ? $"{parts[0]}, {string.Join(' ', parts[1].Select(d => digits[d - '0']))}"
            : number;
    }
}
