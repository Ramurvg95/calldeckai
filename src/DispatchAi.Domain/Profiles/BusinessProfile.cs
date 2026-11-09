namespace DispatchAi.Domain.Profiles;

/// <summary>
/// A business's approved facts (business-profile spec). The assistant speaks only from these.
/// </summary>
/// <param name="TimeZone">IANA time zone id, for example <c>America/Chicago</c>.</param>
/// <param name="Hours">Opening intervals; a day with none is closed. Overnight intervals are not supported.</param>
/// <param name="ApprovedGuidance">Non-emergency tips the business has approved; never safety instructions (design D10).</param>
/// <param name="AdditionalInstructions">Tenant preferences for the assistant, quoted in the prompt and length-limited.</param>
/// <param name="EnabledTrades">At least one trade with a platform workflow definition.</param>
public sealed record BusinessProfile(
    string BusinessName,
    string TimeZone,
    IReadOnlyList<BusinessHours> Hours,
    string ServiceAreaDescription,
    IReadOnlyList<string> ServicedPostalCodes,
    string Greeting,
    string ApprovedGuidance,
    string AdditionalInstructions,
    IReadOnlyList<string> EnabledTrades)
{
    /// <summary>
    /// Where urgent and safety alerts are emailed (urgent-lead-notifications): 0–5 addresses. None means calls are not
    /// emailed and the dashboard says so.
    /// </summary>
    public IReadOnlyList<string> NotificationEmails { get; init; } = [];

    /// <summary>
    /// Where a caller who asks for a person is transferred (live-transfer), in E.164. None: callers are offered a
    /// callback instead. Never taken from tool arguments.
    /// </summary>
    public string? TransferNumber { get; init; }

    /// <summary>When transfers are made, in the business's local time. Null: its opening <see cref="Hours"/>.</summary>
    public IReadOnlyList<BusinessHours>? TransferHours { get; init; }
}

/// <summary>One opening interval in the business's local time. <see cref="Closes"/> must be after <see cref="Opens"/>.</summary>
public sealed record BusinessHours(DayOfWeek Day, TimeOnly Opens, TimeOnly Closes);

/// <summary>Length limits for profile text. Only <see cref="AdditionalInstructionsMaxLength"/> is configurable by spec.</summary>
public sealed record ProfileLimits
{
    public int BusinessNameMaxLength { get; init; } = 100;

    public int GreetingMaxLength { get; init; } = 300;

    public int ServiceAreaDescriptionMaxLength { get; init; } = 500;

    public int ApprovedGuidanceMaxLength { get; init; } = 2000;

    public int AdditionalInstructionsMaxLength { get; init; } = 1000;

    public int ServicedPostalCodesMaxCount { get; init; } = 500;
}
