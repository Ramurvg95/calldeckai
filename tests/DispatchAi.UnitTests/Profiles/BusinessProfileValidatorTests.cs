using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Domain.Validation;

namespace DispatchAi.UnitTests.Profiles;

public sealed class BusinessProfileValidatorTests
{
    private static readonly IReadOnlySet<string> KnownTrades = new HashSet<string> { "plumbing", "hvac", "electrical" };
    private static readonly ProfileLimits Limits = new();

    public static BusinessProfile ValidProfile() => new(
        BusinessName: "Main Street Plumbing",
        TimeZone: "America/Chicago",
        Hours:
        [
            new(DayOfWeek.Monday, new(8, 0), new(12, 0)),
            new(DayOfWeek.Monday, new(13, 0), new(17, 0)),
            new(DayOfWeek.Saturday, new(9, 0), new(13, 0)),
        ],
        ServiceAreaDescription: "Springfield and surrounding towns",
        ServicedPostalCodes: ["62701", "62702"],
        Greeting: "Thanks for calling Main Street Plumbing.",
        ApprovedGuidance: "",
        AdditionalInstructions: "Please be brief.",
        EnabledTrades: ["plumbing"]);

    private static IReadOnlyList<ValidationError> Validate(BusinessProfile profile) =>
        BusinessProfileValidator.Validate(profile, KnownTrades, Limits);

    [Fact]
    public void Valid_profile_has_no_errors() => Assert.Empty(Validate(ValidProfile()));

    // --- spec scenarios ---

    [Fact]
    public void Invalid_time_zone_names_the_time_zone_field()
    {
        var error = Assert.Single(Validate(ValidProfile() with { TimeZone = "Mars/Olympus" }));

        Assert.Equal("timeZone", error.Field);
    }

    // --- urgent-lead-notifications: notification addresses ---

    [Fact]
    public void Invalid_notification_address_rejected()
    {
        var error = Assert.Single(Validate(ValidProfile() with { NotificationEmails = ["owner(at)example"] }));

        Assert.Equal("notificationEmails", error.Field);
        Assert.Contains("owner(at)example", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("owner@example.com")]
    [InlineData("Pat.Owner+alerts@mail.example.co.uk")]
    public void Valid_notification_addresses_are_accepted(string email) =>
        Assert.Empty(Validate(ValidProfile() with { NotificationEmails = [email] }));

    [Fact]
    public void No_notification_address_is_valid() => Assert.Empty(Validate(ValidProfile() with { NotificationEmails = [] }));

    [Fact]
    public void At_most_five_notification_addresses()
    {
        var six = Enumerable.Range(1, 6).Select(i => $"owner{i}@example.com").ToList();

        Assert.Equal("notificationEmails", Assert.Single(Validate(ValidProfile() with { NotificationEmails = six })).Field);
        Assert.Empty(Validate(ValidProfile() with { NotificationEmails = six[..5] }));
    }

    [Fact]
    public void A_notification_address_listed_twice_in_different_case_is_rejected()
    {
        var error = Assert.Single(Validate(ValidProfile() with { NotificationEmails = ["owner@example.com", "Owner@Example.com"] }));

        Assert.Contains("more than once", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("owner@example")]
    [InlineData("owner example.com")]
    [InlineData("@example.com")]
    [InlineData("owner@@example.com")]
    public void Malformed_notification_addresses_are_rejected(string email) =>
        Assert.Equal("notificationEmails", Assert.Single(Validate(ValidProfile() with { NotificationEmails = [email] })).Field);

    [Fact]
    public void An_over_long_notification_address_is_rejected() =>
        Assert.Single(Validate(ValidProfile() with { NotificationEmails = [new string('a', 250) + "@example.com"] }));

    [Fact]
    public void Hours_with_end_before_start_are_rejected()
    {
        var error = Assert.Single(Validate(ValidProfile() with
        {
            Hours = [new(DayOfWeek.Tuesday, new(17, 0), new(8, 0))],
        }));

        Assert.Equal("hours[0]", error.Field);
    }

    [Fact]
    public void Over_long_additional_instructions_are_rejected()
    {
        var error = Assert.Single(Validate(ValidProfile() with { AdditionalInstructions = new string('x', 1001) }));

        Assert.Equal("additionalInstructions", error.Field);
    }

    [Fact]
    public void Additional_instructions_at_the_limit_are_accepted() =>
        Assert.Empty(Validate(ValidProfile() with { AdditionalInstructions = new string('x', 1000) }));

    [Fact]
    public void Additional_instructions_limit_is_configurable() =>
        Assert.Single(BusinessProfileValidator.Validate(
            ValidProfile() with { AdditionalInstructions = new string('x', 101) },
            KnownTrades,
            Limits with { AdditionalInstructionsMaxLength = 100 }));

    [Fact]
    public void Profile_with_no_trade_is_rejected()
    {
        var error = Assert.Single(Validate(ValidProfile() with { EnabledTrades = [] }));

        Assert.Equal("enabledTrades", error.Field);
    }

    [Fact]
    public void Unknown_trade_is_rejected_because_it_has_no_definition()
    {
        var error = Assert.Single(Validate(ValidProfile() with { EnabledTrades = ["plumbing", "roofing"] }));

        Assert.Equal("enabledTrades", error.Field);
        Assert.Contains("roofing", error.Message);
        Assert.Contains("no platform workflow definition", error.Message);
    }

    // --- further rules ---

    [Theory]
    [InlineData("UTC")]
    [InlineData("America/New_York")]
    [InlineData("Europe/London")]
    public void Iana_time_zones_are_accepted(string timeZone) =>
        Assert.Empty(Validate(ValidProfile() with { TimeZone = timeZone }));

    [Theory]
    [InlineData("Central Standard Time")] // a Windows id, not IANA
    [InlineData("")]
    public void Non_iana_time_zones_are_rejected(string timeZone) =>
        Assert.Equal("timeZone", Assert.Single(Validate(ValidProfile() with { TimeZone = timeZone })).Field);

    [Fact]
    public void Equal_open_and_close_is_rejected() =>
        Assert.Single(Validate(ValidProfile() with { Hours = [new(DayOfWeek.Friday, new(9, 0), new(9, 0))] }));

    [Fact]
    public void Overlapping_intervals_on_a_day_are_rejected() =>
        Assert.Equal("hours", Assert.Single(Validate(ValidProfile() with
        {
            Hours = [new(DayOfWeek.Friday, new(8, 0), new(12, 0)), new(DayOfWeek.Friday, new(11, 0), new(15, 0))],
        })).Field);

    [Fact]
    public void Closed_every_day_is_allowed() => Assert.Empty(Validate(ValidProfile() with { Hours = [] }));

    [Fact]
    public void Duplicate_trade_is_rejected() =>
        Assert.Single(Validate(ValidProfile() with { EnabledTrades = ["plumbing", "plumbing"] }));

    [Theory]
    [InlineData("")]
    [InlineData("12345678901")]
    [InlineData("62701;DROP")]
    public void Invalid_postal_codes_are_rejected(string code) =>
        Assert.Equal("servicedPostalCodes", Assert.Single(Validate(ValidProfile() with { ServicedPostalCodes = [code] })).Field);

    [Fact]
    public void Missing_name_and_greeting_are_both_reported() =>
        Assert.Equal(2, Validate(ValidProfile() with { BusinessName = " ", Greeting = "" }).Count);

    // --- phone number assignment ---

    [Fact]
    public void Valid_phone_assignment_has_no_errors() =>
        Assert.Empty(new PhoneNumberAssignment("+15555550100", "vapi", "pn_123").Validate());

    [Theory]
    [InlineData("5555550100", "vapi", "pn_1", "e164")]
    [InlineData("+05555550100", "vapi", "pn_1", "e164")]
    [InlineData("+15555550100", "Vapi", "pn_1", "provider")]
    [InlineData("+15555550100", "vapi", "pn#1", "providerNumberId")]
    [InlineData("+15555550100", "vapi", "", "providerNumberId")]
    public void Invalid_phone_assignments_name_the_field(string e164, string provider, string id, string field) =>
        Assert.Equal(field, Assert.Single(new PhoneNumberAssignment(e164, provider, id).Validate()).Field);

    // --- live-transfer: transfer number and hours ---

    [Theory]
    [InlineData("+12175550199")]
    [InlineData("+442071838750")]
    public void Valid_transfer_number_is_accepted(string number) =>
        Assert.Empty(Validate(ValidProfile() with { TransferNumber = number }));

    [Theory]
    [InlineData("217-555-0199")]
    [InlineData("12175550199")]
    [InlineData("+02175550199")]
    [InlineData("+1217")]
    [InlineData("+1217555019912345")]
    [InlineData("+1 217 555 0199")]
    [InlineData("")]
    public void Invalid_transfer_number_is_rejected(string number)
    {
        var error = Assert.Single(Validate(ValidProfile() with { TransferNumber = number }));

        Assert.Equal("transferNumber", error.Field);
    }

    [Fact]
    public void No_transfer_number_or_hours_is_valid() =>
        Assert.Empty(Validate(ValidProfile() with { TransferNumber = null, TransferHours = null }));

    [Fact]
    public void Overlapping_transfer_hours_are_rejected()
    {
        var error = Assert.Single(Validate(ValidProfile() with
        {
            TransferHours = [new(DayOfWeek.Tuesday, new(9, 0), new(12, 0)), new(DayOfWeek.Tuesday, new(11, 0), new(15, 0))],
        }));

        Assert.Equal(("transferHours", "Tuesday has overlapping intervals."), (error.Field, error.Message));
    }

    [Fact]
    public void Transfer_hours_closing_before_opening_name_the_interval()
    {
        var error = Assert.Single(Validate(ValidProfile() with { TransferHours = [new(DayOfWeek.Friday, new(17, 0), new(9, 0))] }));

        Assert.Equal("transferHours[0]", error.Field);
    }

    [Fact]
    public void Empty_transfer_hours_are_valid_and_mean_never() =>
        Assert.Empty(Validate(ValidProfile() with { TransferHours = [] }));

    // --- business-types task 1.1: trades belong to home services ---

    [Fact]
    public void A_profile_is_home_services_unless_it_says_otherwise() =>
        Assert.Equal(BusinessType.HomeServices, ValidProfile().BusinessType);

    [Fact]
    public void Restaurant_created_without_trades()
    {
        var restaurant = ValidProfile() with { BusinessName = "Luigi's Pizza", EnabledTrades = [], BusinessType = BusinessType.Restaurant };

        Assert.Empty(Validate(restaurant));
    }

    [Fact]
    public void A_restaurant_with_a_trade_is_refused()
    {
        var error = Assert.Single(Validate(ValidProfile() with { BusinessType = BusinessType.Restaurant }));

        Assert.Equal(("enabledTrades", "Restaurants have no trades."), (error.Field, error.Message));
    }

    [Fact]
    public void Home_services_still_need_a_trade()
    {
        var error = Assert.Single(Validate(ValidProfile() with { EnabledTrades = [] }));

        Assert.Equal("enabledTrades", error.Field);
    }

    [Fact]
    public void An_unknown_type_is_refused() =>
        Assert.Contains(Validate(ValidProfile() with { BusinessType = (BusinessType)99 }), e => e.Field == "businessType");

    // --- phone-ordering task 1.1: ordering settings (design P1) ---

    private static BusinessProfile Restaurant(OrderingSettings? ordering) =>
        ValidProfile() with { EnabledTrades = [], BusinessType = BusinessType.Restaurant, Ordering = ordering };

    [Fact]
    public void A_restaurant_without_ordering_settings_uses_the_defaults()
    {
        Assert.Empty(Validate(Restaurant(null)));
        Assert.Equal((true, 0, 20, 15, 30, 30_000L), (OrderingSettings.Defaults.AcceptingOrders, OrderingSettings.Defaults.TaxRateBasisPoints,
            OrderingSettings.Defaults.PrepMinutes, OrderingSettings.Defaults.LastOrderMinutesBeforeClose, OrderingSettings.Defaults.MaxItems, OrderingSettings.Defaults.MaxTotalCents));
    }

    [Theory]
    [InlineData("taxRateBasisPoints", 2001)]
    [InlineData("taxRateBasisPoints", -1)]
    [InlineData("prepMinutes", 4)]
    [InlineData("prepMinutes", 181)]
    [InlineData("lastOrderMinutesBeforeClose", 121)]
    [InlineData("maxItems", 0)]
    [InlineData("maxTotalCents", 999)]
    [InlineData("maxTotalCents", 500_001)]
    public void Ordering_settings_out_of_range_are_refused(string field, long value)
    {
        var o = OrderingSettings.Defaults;
        var ordering = field switch
        {
            "taxRateBasisPoints" => o with { TaxRateBasisPoints = (int)value },
            "prepMinutes" => o with { PrepMinutes = (int)value },
            "lastOrderMinutesBeforeClose" => o with { LastOrderMinutesBeforeClose = (int)value },
            "maxItems" => o with { MaxItems = (int)value },
            _ => o with { MaxTotalCents = value },
        };

        Assert.Equal($"ordering.{field}", Assert.Single(Validate(Restaurant(ordering))).Field);
    }

    [Fact]
    public void The_edges_of_each_range_are_valid() =>
        Assert.Empty(Validate(Restaurant(new OrderingSettings { TaxRateBasisPoints = 2000, PrepMinutes = 5, LastOrderMinutesBeforeClose = 0, MaxItems = 100, MaxTotalCents = 1_000 })));

    [Fact]
    public void Home_services_take_no_phone_orders() =>
        Assert.Equal("ordering", Assert.Single(Validate(ValidProfile() with { Ordering = OrderingSettings.Defaults })).Field);
}

