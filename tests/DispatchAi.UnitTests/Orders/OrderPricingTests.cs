using DispatchAi.Domain.Orders;

namespace DispatchAi.UnitTests.Orders;

/// <summary>phone-ordering task 1.2: the order model and pricing (design P4).</summary>
public sealed class OrderPricingTests
{
    private static OrderLine Line(string id, long price, int quantity, params long[] deltas) =>
        new(id, "it_aaaaaaaaaa", "Item", quantity, [.. deltas.Select((d, i) => new OrderChoice("cg_aaaaaaaaaa", "Size", $"op_{i}aaaaaaaaa", $"Option {i}", d))], price, null);

    // spec: "Total read back"
    [Fact]
    public void Two_large_pizzas_and_a_lemonade_at_825_basis_points()
    {
        var lines = new[] { Line("L1", 1200, 2, 600), Line("L2", 300, 1) };

        var totals = OrderPricing.Totals(lines, 825);

        Assert.Equal((3900L, 322L, 4222L), (totals.SubtotalCents, totals.TaxCents, totals.TotalCents));
        Assert.Equal(("$39.00", "$3.22", "$42.22"), (OrderPricing.Money(totals.SubtotalCents), OrderPricing.Money(totals.TaxCents), OrderPricing.Money(totals.TotalCents)));
        Assert.Equal("8.25%", OrderPricing.Rate(825));
    }

    [Theory]
    [InlineData(1, 5000, 1)]      // exactly half a cent rounds up
    [InlineData(1, 4999, 0)]      // just under half rounds down
    [InlineData(3900, 825, 322)]  // 321.75
    [InlineData(1000, 825, 83)]   // 82.5
    [InlineData(999, 825, 82)]    // 82.4175
    [InlineData(0, 825, 0)]
    [InlineData(123_456, 0, 0)]
    public void Tax_rounds_half_up_to_the_cent(long subtotal, int rate, long tax) => Assert.Equal(tax, OrderPricing.Tax(subtotal, rate));

    [Fact]
    public void A_line_is_the_item_and_its_choices_times_the_quantity()
    {
        var line = Line("L1", 1400, 3, 1200, -50);

        Assert.Equal((2550L, 7650L), (line.UnitPriceCents, line.LineTotalCents));
    }

    [Fact]
    public void Large_orders_do_not_overflow() =>
        Assert.Equal(1_000_000L * 100 * 2000 / 10_000, OrderPricing.Tax(100_000_000, 2000));

    [Fact]
    public void Negative_amounts_are_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderPricing.Tax(-1, 825));

    [Fact]
    public void Money_has_thousands_separators() => Assert.Equal("$1,234.50", OrderPricing.Money(123_450));
}
