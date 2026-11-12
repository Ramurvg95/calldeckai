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
