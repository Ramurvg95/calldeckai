using DispatchAi.Domain.BusinessProfiles;

namespace DispatchAi.UnitTests.BusinessProfiles;

public sealed class BusinessProfileValidationTests
{
    private static readonly IReadOnlySet<string> s_supported = new HashSet<string> { "plumbing", "hvac", "electrical" };

    public static BusinessProfile ValidProfile() => new(
        BusinessName: "Main Street Plumbing",
        TimeZoneId: "America/Chicago",
        WeeklyHours: [new(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(17, 0))],
        ServiceAreaDescription: "Springfield and nearby towns",
        ServicedPostalCodes: ["62701", "62702"],
        EnabledTrades: ["plumbing"],
        Greeting: "Thanks for calling Main Street Plumbing.",
        ApprovedGuidance: "",
        AdditionalInstructions: "");

    [Fact]
    public void A_complete_profile_is_valid()
    {
        Assert.Empty(ValidProfile().Validate(s_supported));
    }

    // Spec scenario: "Profile with an invalid time zone is rejected" (the error names the field).
    [Fact]
    public void Unknown_time_zone_is_rejected_naming_the_field()
    {
        var error = Assert.Single((ValidProfile() with { TimeZoneId = "Mars/Olympus" }).Validate(s_supported));

        Assert.Equal(nameof(BusinessProfile.TimeZoneId), error.Field);
        Assert.Contains("Mars/Olympus", error.Message);
    }

    [Fact]
    public void Windows_time_zone_ids_are_rejected_in_favour_of_IANA_ids()
    {
        var errors = (ValidProfile() with { TimeZoneId = "Central Standard Time" }).Validate(s_supported);

        Assert.Contains(errors, e => e.Field == nameof(BusinessProfile.TimeZoneId));
    }

    // Spec scenario: "Business hours with end before start are rejected".
    [Fact]
    public void Closing_before_opening_is_rejected()
    {
        var profile = ValidProfile() with { WeeklyHours = [new(DayOfWeek.Monday, new TimeOnly(17, 0), new TimeOnly(8, 0))] };

        var error = Assert.Single(profile.Validate(s_supported));

        Assert.Equal(nameof(BusinessProfile.WeeklyHours), error.Field);
    }

    [Fact]
    public void A_day_listed_twice_is_rejected()
    {
        var profile = ValidProfile() with
        {
            WeeklyHours =
            [
                new(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(12, 0)),
                new(DayOfWeek.Monday, new TimeOnly(13, 0), new TimeOnly(17, 0)),
            ],
        };

        Assert.Contains(profile.Validate(s_supported), e => e.Field == nameof(BusinessProfile.WeeklyHours));
    }

    // Spec scenario: "Over-long additional instructions are rejected" (default maximum 1,000 characters).
    [Fact]
    public void Additional_instructions_over_the_limit_are_rejected()
    {
        Assert.Empty((ValidProfile() with { AdditionalInstructions = new string('x', 1_000) }).Validate(s_supported));

        var error = Assert.Single((ValidProfile() with { AdditionalInstructions = new string('x', 1_001) }).Validate(s_supported));
        Assert.Equal(nameof(BusinessProfile.AdditionalInstructions), error.Field);
    }

    // Spec scenario: "Profile with no trade is rejected".
    [Fact]
    public void A_profile_with_no_trade_is_rejected()
    {
        var error = Assert.Single((ValidProfile() with { EnabledTrades = [] }).Validate(s_supported));

        Assert.Equal(nameof(BusinessProfile.EnabledTrades), error.Field);
    }

    // Spec scenario: "Unknown trade is rejected" (roofing has no platform workflow definition).
    [Fact]
    public void An_unsupported_trade_is_rejected()
    {
        var error = Assert.Single((ValidProfile() with { EnabledTrades = ["plumbing", "roofing"] }).Validate(s_supported));

        Assert.Equal(nameof(BusinessProfile.EnabledTrades), error.Field);
        Assert.Contains("roofing", error.Message);
        Assert.Contains("no platform workflow definition", error.Message);
    }

    [Theory]
    [InlineData("6270")]
    [InlineData("62701-1234")]
    [InlineData("ABCDE")]
    public void Postal_codes_must_be_five_digits(string code)
    {
        var errors = (ValidProfile() with { ServicedPostalCodes = [code] }).Validate(s_supported);

        Assert.Contains(errors, e => e.Field == nameof(BusinessProfile.ServicedPostalCodes));
    }

    [Fact]
    public void A_missing_business_name_is_rejected()
    {
        Assert.Contains((ValidProfile() with { BusinessName = " " }).Validate(s_supported),
            e => e.Field == nameof(BusinessProfile.BusinessName));
    }
}
