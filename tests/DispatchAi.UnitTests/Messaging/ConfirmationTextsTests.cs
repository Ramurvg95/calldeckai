using DispatchAi.Application.Messaging;

namespace DispatchAi.UnitTests.Messaging;

/// <summary>Caller-confirmations task 2.2: the texts of design T4.</summary>
public sealed class ConfirmationTextsTests
{
    private static readonly DateTimeOffset TuesdayTwoPm = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void Booking_confirmation_names_the_business_time_address_number_and_opt_out()
    {
        var text = ConfirmationTexts.Booking("Main Street Home Services", TuesdayTwoPm, "1 Main Street, Springfield 62701", "+14016846065");

        Assert.Equal(
            "Main Street Home Services via Calldeck AI: your appointment is confirmed for Tuesday, November 10 at 2 PM at 1 Main Street, Springfield 62701. Questions? Call +1 401 684 6065. Reply STOP to opt out.",
            text);
        Assert.True(ConfirmationTexts.IsGsm7(text));
        Assert.Equal(2, ConfirmationTexts.Segments(text));
    }

    [Fact]
    public void Callback_confirmation_promises_no_time()
    {
        var text = ConfirmationTexts.Callback("Main Street Home Services", "+14016846065");

        Assert.Equal("Main Street Home Services via Calldeck AI: we received your request and will call you back. Questions? Call +1 401 684 6065. Reply STOP to opt out.", text);
        Assert.DoesNotMatch(@"\d{1,2}(:\d\d)? ?(AM|PM)|today|tomorrow|within|minutes|hours", text);
        Assert.Equal(1, ConfirmationTexts.Segments(text));
    }

    [Fact]
    public void Texts_contain_no_prices_or_arrival_promises()
    {
        foreach (var text in new[]
        {
            ConfirmationTexts.Booking("Main Street Home Services", TuesdayTwoPm, "1 Main Street", "+14016846065"),
            ConfirmationTexts.Callback("Main Street Home Services", "+14016846065"),
        })
        {
            Assert.DoesNotContain("$", text, StringComparison.Ordinal);
            Assert.DoesNotContain("arrive", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("free", text, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("Reply STOP to opt out.", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Without_a_business_number_the_questions_sentence_is_left_out() =>
        Assert.Equal(
            "Main Street Home Services via Calldeck AI: we received your request and will call you back. Reply STOP to opt out.",
            ConfirmationTexts.Callback("Main Street Home Services", null));

    [Fact]
    public void Typographic_and_non_gsm_characters_never_reach_the_text()
    {
        var text = ConfirmationTexts.Booking("Joe’s Plumbing — “24/7” 🔧", TuesdayTwoPm, "12 Café Street\n Apt 3", "+14016846065");

        Assert.StartsWith("Joe's Plumbing - \"24/7\" via Calldeck AI: your appointment", text, StringComparison.Ordinal);
        Assert.Contains(" at 12 Café Street Apt 3.", text, StringComparison.Ordinal); // é is in GSM-7
        Assert.True(ConfirmationTexts.IsGsm7(text));
    }

    [Fact]
    public void A_long_address_is_shortened_to_keep_two_segments_and_the_time_is_kept()
    {
        var text = ConfirmationTexts.Booking("Main Street Home Services", TuesdayTwoPm, string.Join(", ", Enumerable.Repeat("Building 4 Unit 12 Long Industrial Estate Road", 6)), "+14016846065");

        Assert.True(ConfirmationTexts.Segments(text) <= ConfirmationTexts.MaxSegments, $"{text.Length} characters");
        Assert.Contains("Tuesday, November 10 at 2 PM", text, StringComparison.Ordinal);
        Assert.Contains("...", text, StringComparison.Ordinal);
        Assert.EndsWith("Reply STOP to opt out.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(160, 1)]
    [InlineData(161, 2)]
    [InlineData(306, 2)]
    [InlineData(307, 3)]
    public void Segments_follow_the_gsm7_limits(int length, int segments) =>
        Assert.Equal(segments, ConfirmationTexts.Segments(new string('a', length)));

    [Fact]
    public void Extension_characters_count_twice() => Assert.Equal(2, ConfirmationTexts.Segments(new string('a', 159) + "€"));

    [Theory]
    [InlineData("+14016846065", "+1 401 684 6065")]
    [InlineData("+442071838750", "+442071838750")]
    public void Business_numbers_read_naturally(string e164, string readable) => Assert.Equal(readable, ConfirmationTexts.Readable(e164));

    // phone-ordering task 3.2 (design P6)

    private static readonly DateTimeOffset PickupSixForty = new(2026, 11, 10, 18, 40, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void Order_confirmation_names_the_number_total_pickup_time_and_payment()
    {
        var text = ConfirmationTexts.Order("Hyderabadi House", "K-104", 4222, PickupSixForty, "+14016846065");

        Assert.Equal(
            "Hyderabadi House via Calldeck AI: order K-104 confirmed, $42.22, ready about 6:40 PM. Pay at pickup. Questions? Call +1 401 684 6065. Reply STOP to opt out.",
            text);
        Assert.True(ConfirmationTexts.IsGsm7(text));
        Assert.Equal(1, ConfirmationTexts.Segments(text));
    }

    [Fact]
    public void Order_confirmation_stays_gsm7_and_in_two_segments_and_never_loses_the_order_facts()
    {
        var fancy = "Café “Saffron” — Biryani & Kebab House 🍛 " + new string('x', 250);

        var text = ConfirmationTexts.Order(fancy, "K-104", 123_456, PickupSixForty, "+14016846065");

        Assert.True(ConfirmationTexts.IsGsm7(text));
        Assert.True(ConfirmationTexts.Segments(text) <= ConfirmationTexts.MaxSegments, text);
        Assert.Contains(": order K-104 confirmed, $1,234.56, ready about 6:40 PM. Pay at pickup.", text, StringComparison.Ordinal);
        Assert.StartsWith("Café \"Saffron\" - Biryani & Kebab House xxx", text, StringComparison.Ordinal); // é is GSM-7; the emoji is dropped
        Assert.Contains(" via Calldeck AI: order K-104", text, StringComparison.Ordinal); // the brand is never shortened away
        Assert.EndsWith(" Reply STOP to opt out.", text, StringComparison.Ordinal);
    }

    // kitchen-orders task 2.2 (design K4)
    [Fact]
    public void Order_ready_names_the_number_only()
    {
        var text = ConfirmationTexts.OrderReady("Hyderabadi House", "C-101", null);

        Assert.Equal("Hyderabadi House via Calldeck AI: your order C-101 is ready for pickup. Reply STOP to opt out.", text);
        Assert.True(ConfirmationTexts.IsGsm7(text));
        Assert.Equal(1, ConfirmationTexts.Segments(text));
        Assert.DoesNotMatch(@"\$|\d{1,2}:\d\d", text); // no prices or times
    }

    [Fact]
    public void Order_ready_stays_gsm7_and_in_two_segments_and_keeps_the_number()
    {
        var text = ConfirmationTexts.OrderReady("Café “Saffron” 🍛 " + new string('x', 300), "C-101", "+14016846065");

        Assert.True(ConfirmationTexts.IsGsm7(text));
        Assert.True(ConfirmationTexts.Segments(text) <= ConfirmationTexts.MaxSegments, text);
        Assert.Contains(": your order C-101 is ready for pickup. Questions? Call +1 401 684 6065. Reply STOP to opt out.", text, StringComparison.Ordinal);
    }

    // texting-compliance 1.1: every text names the registered brand after the business, and keeps it when shortened.
    [Fact]
    public void Every_text_names_the_business_then_the_registered_brand()
    {
        var texts = new[]
        {
            ConfirmationTexts.Booking("Main Street Home Services", TuesdayTwoPm, "1 Main Street", "+14016846065"),
            ConfirmationTexts.Callback("Main Street Home Services", "+14016846065"),
            ConfirmationTexts.Order("Main Street Home Services", "K-104", 4222, PickupSixForty, "+14016846065"),
            ConfirmationTexts.OrderReady("Main Street Home Services", "C-101", "+14016846065"),
        };

        Assert.Equal("Calldeck AI", ConfirmationTexts.PlatformBrand);
        Assert.All(texts, t => Assert.StartsWith("Main Street Home Services via Calldeck AI: ", t, StringComparison.Ordinal));
        Assert.All(texts, t => Assert.EndsWith(" Reply STOP to opt out.", t, StringComparison.Ordinal));
    }

    [Fact]
    public void A_typical_order_confirmation_still_fits_one_segment() =>
        Assert.Equal(1, ConfirmationTexts.Segments(ConfirmationTexts.Order("Hyderabadi House", "K-104", 4222, PickupSixForty, "+14016846065")));

    [Fact]
    public void A_very_long_name_is_shortened_in_every_text_but_the_brand_and_opt_out_stay()
    {
        var name = "Café “Saffron” 🍛 " + new string('x', 300);
        foreach (var text in new[]
                 {
                     ConfirmationTexts.Callback(name, "+14016846065"),
                     ConfirmationTexts.Order(name, "K-104", 4222, PickupSixForty, "+14016846065"),
                     ConfirmationTexts.OrderReady(name, "C-101", "+14016846065"),
                 })
        {
            Assert.True(ConfirmationTexts.Segments(text) <= ConfirmationTexts.MaxSegments, text);
            Assert.Contains("... via Calldeck AI: ", text, StringComparison.Ordinal);
            Assert.EndsWith(" Reply STOP to opt out.", text, StringComparison.Ordinal);
            Assert.True(ConfirmationTexts.IsGsm7(text));
        }
    }

    // pickup-change: the new time, the order number, the brand and the opt-out; nothing else.
    [Fact]
    public void Pickup_changed_names_the_order_and_its_new_time()
    {
        var text = ConfirmationTexts.PickupChanged("Hyderabadi House", "W-101", new DateTimeOffset(2026, 11, 30, 19, 0, 0, TimeSpan.FromHours(-6)), "+14016846065");

        Assert.Equal("Hyderabadi House via Calldeck AI: order W-101 pickup is now 7:00 PM. Questions? Call +1 401 684 6065. Reply STOP to opt out.", text);
        Assert.Equal(1, ConfirmationTexts.Segments(text));
        Assert.DoesNotContain("$", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Pickup_changed_keeps_two_segments_with_a_very_long_name()
    {
        var text = ConfirmationTexts.PickupChanged("Café “Saffron” 🍛 " + new string('x', 300), "W-101", new DateTimeOffset(2026, 11, 30, 19, 0, 0, TimeSpan.FromHours(-6)), "+14016846065");

        Assert.True(ConfirmationTexts.Segments(text) <= ConfirmationTexts.MaxSegments, text);
        Assert.Contains("... via Calldeck AI: order W-101 pickup is now 7:00 PM.", text, StringComparison.Ordinal);
        Assert.True(ConfirmationTexts.IsGsm7(text));
    }
}
