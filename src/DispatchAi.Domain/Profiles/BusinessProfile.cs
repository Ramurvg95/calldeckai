namespace DispatchAi.Domain.Profiles;

/// <summary>
/// A business's approved facts (business-profile spec). The assistant speaks only from these.
/// </summary>
/// <param name="TimeZone">IANA time zone id, for example <c>America/Chicago</c>.</param>
/// <param name="Hours">Opening intervals; a day with none is closed. Overnight intervals are not supported.</param>
/// <param name="ApprovedGuidance">Non-emergency tips the business has approved; never safety instructions (design D10).</param>
/// <param name="AdditionalInstructions">Tenant preferences for the assistant, quoted in the prompt and length-limited.</param>
/// <param name="EnabledTrades">Home services: at least one trade with a platform workflow definition. Restaurants: none.</param>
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

    /// <summary>
    /// What kind of business this is (business-types design B1). Fixed when the business is created. A profile stored
    /// before types existed has none, and reads as <see cref="BusinessType.HomeServices"/>.
    /// </summary>
    public BusinessType BusinessType { get; init; } = BusinessType.HomeServices;

    /// <summary>How a restaurant takes phone orders (phone-ordering design P1). Null: the defaults. Restaurants only.</summary>
    public OrderingSettings? Ordering { get; init; }

    /// <summary>
    /// Whether the first words say the caller has reached an AI assistant (natural-greeting). On by default, and for
    /// profiles saved before the setting. Either way the assistant says it is an AI when asked, and never claims to be
    /// a person.
    /// </summary>
    public bool AnnounceAi { get; init; } = true;
}

/// <summary>A restaurant's phone-order settings (phone-ordering design P1).</summary>
public sealed record OrderingSettings
{
    public static OrderingSettings Defaults { get; } = new();

    public bool AcceptingOrders { get; init; } = true;

    /// <summary>Applied to the subtotal: 825 is 8.25%.</summary>
    public int TaxRateBasisPoints { get; init; }

    /// <summary>The usual time from order to pickup.</summary>
    public int PrepMinutes { get; init; } = 20;

    /// <summary>Orders end this long before closing.</summary>
    public int LastOrderMinutesBeforeClose { get; init; } = 15;

    /// <summary>Larger orders are for a person (transfer or callback).</summary>
    public int MaxItems { get; init; } = 30;

    public long MaxTotalCents { get; init; } = 30_000;

    /// <summary>
    /// While ordering is closed but opens later the same day, take orders for pickup after opening (ordering-hours).
    /// Off by default: no order while closed.
    /// </summary>
    public bool AcceptOrdersAhead { get; init; }
}

/// <summary>A kind of business: it decides the assistant, its tools and the settings that apply (business-types).</summary>
public enum BusinessType
{
    /// <summary>Plumbing, HVAC and electrical: trades, intake, booking and callbacks.</summary>
    HomeServices,

    /// <summary>Phone orders from a menu.</summary>
    Restaurant,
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
