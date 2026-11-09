using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Transfers;

namespace DispatchAi.UnitTests.Transfers;

/// <summary>Live-transfer task 1.2: the rules of design X2, in the business's time zone.</summary>
public sealed class TransferRulesTests
{
    // Chicago: CST is UTC-6, CDT UTC-5. Daylight saving starts 2026-03-08 and ends 2026-11-01.
    private static readonly BusinessProfile Profile =
        new BusinessProfile(
            "Main Street Plumbing", "America/Chicago",
            [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                .Select(d => new BusinessHours(d, new TimeOnly(8, 0), new TimeOnly(17, 0)))],
            "", [], "Hi", "", "", ["plumbing"])
        {
            TransferNumber = "+12175550199",
        };

    private static TransferDecision Decide(DateTimeOffset nowUtc, BusinessProfile? profile = null, bool escalated = false, bool attempted = false) =>
        TransferRules.Decide(profile ?? Profile, escalated, attempted, nowUtc);

    private static readonly DateTimeOffset TuesdayTenLocal = new(2026, 11, 10, 16, 0, 0, TimeSpan.Zero); // 10:00 CST

    [Fact]
    public void Transfer_during_business_hours_goes_to_the_configured_number() =>
        Assert.Equal(new TransferAllowed("+12175550199"), Decide(TuesdayTenLocal));

    [Fact]
    public void Outside_transfer_hours_on_a_closed_day_is_refused() =>
        Assert.Equal(new TransferRefused(TransferRefusal.OutsideHours), Decide(new(2026, 11, 15, 16, 0, 0, TimeSpan.Zero))); // Sunday 10:00

    [Theory]
    [InlineData(13, 59, false)] // 07:59 CST
    [InlineData(14, 0, true)] // 08:00: opening time included
    [InlineData(22, 59, true)] // 16:59
    [InlineData(23, 0, false)] // 17:00: closing time excluded
    public void Opening_time_is_included_and_closing_time_is_not(int utcHour, int minute, bool allowed) =>
        Assert.Equal(allowed, Decide(new(2026, 11, 10, utcHour, minute, 0, TimeSpan.Zero)) is TransferAllowed);

    [Fact]
    public void No_transfer_number_configured_is_refused() =>
        Assert.Equal(new TransferRefused(TransferRefusal.NoTransferNumber), Decide(TuesdayTenLocal, Profile with { TransferNumber = null }));

    [Fact]
    public void Safety_escalated_call_is_refused_before_every_other_rule() =>
        Assert.Equal(
            new TransferRefused(TransferRefusal.SafetyEscalated),
            Decide(new(2026, 11, 15, 16, 0, 0, TimeSpan.Zero), Profile with { TransferNumber = null }, escalated: true, attempted: true));

    [Fact]
    public void A_second_attempt_in_the_same_call_is_refused() =>
        Assert.Equal(new TransferRefused(TransferRefusal.AlreadyAttempted), Decide(TuesdayTenLocal, attempted: true));

    [Fact]
    public void Transfer_hours_replace_the_opening_hours_when_set()
    {
        var mornings = Profile with { TransferHours = [new(DayOfWeek.Tuesday, new(8, 0), new(9, 0))] };

        Assert.IsType<TransferRefused>(Decide(TuesdayTenLocal, mornings)); // open, but not taking transfers
        Assert.IsType<TransferAllowed>(Decide(new(2026, 11, 10, 14, 30, 0, TimeSpan.Zero), mornings)); // 08:30
        Assert.IsType<TransferRefused>(Decide(TuesdayTenLocal, Profile with { TransferHours = [] })); // never
    }

    [Theory]
    [InlineData("2026-03-06T13:30:00Z", false)] // Friday 07:30 CST, before the change
    [InlineData("2026-03-09T13:30:00Z", true)] // Monday 08:30 CDT, after it: the same UTC time is now open
    [InlineData("2026-10-30T21:30:00Z", true)] // Friday 16:30 CDT
    [InlineData("2026-11-02T22:30:00Z", true)] // Monday 16:30 CST, after fall-back
    [InlineData("2026-11-02T23:00:00Z", false)] // Monday 17:00 CST
    public void Hours_follow_the_daylight_saving_change(string utc, bool allowed) =>
        Assert.Equal(allowed, Decide(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture)) is TransferAllowed);

    [Fact]
    public void Another_time_zone_is_used_as_configured() =>
        Assert.IsType<TransferRefused>(Decide(TuesdayTenLocal, Profile with { TimeZone = "Asia/Tokyo" })); // 01:00 Wednesday in Tokyo
}
