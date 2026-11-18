using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Assistant;

/// <summary>What the voice assistant says first and the instructions it follows, independent of the voice platform.</summary>
public sealed record AssistantPrompt(string FirstMessage, string SystemPrompt);

/// <summary>
/// What a kind of template must contain: its section headings in order, the placeholders each used exactly once
/// (the business name at least once), and which section holds the tenant's preferences. The last section is always
/// the platform's own rules, with no placeholders, so tenant text can never follow it.
/// </summary>
public sealed record PromptShape(string Name, IReadOnlyList<string> Sections, IReadOnlyList<string> Placeholders, int PreferencesSection)
{
    /// <summary>Home services: <c>workflows/prompts/assistant.v{n}.md</c> (design D10).</summary>
    public static PromptShape HomeServices { get; } = new(
        "home services",
        ["# 1. Identity", "# 2. Behaviour rules", "# 3. Approved business facts", "# 4. Services offered", "# 5. Business preferences", "# 6. Safety"],
        [PromptTemplate.BusinessName, PromptTemplate.BusinessFacts, PromptTemplate.Services, PromptTemplate.AdditionalInstructions],
        4);

    /// <summary>A restaurant taking phone orders: <c>restaurant-assistant.v{n}.md</c> (phone-ordering design P2).</summary>
    public static PromptShape Restaurant { get; } = new(
        "restaurant",
        ["# 1. Identity", "# 2. Ordering rules", "# 3. Approved business facts", "# 4. Menu", "# 5. Business preferences", "# 6. Platform rules"],
        [PromptTemplate.BusinessName, PromptTemplate.BusinessFacts, PromptTemplate.Menu, PromptTemplate.AdditionalInstructions],
        4);

    /// <summary>A restaurant with no published menu, or not taking phone orders: <c>restaurant-no-orders.v{n}.md</c>.</summary>
    public static PromptShape RestaurantNoOrders { get; } = new(
        "restaurant without orders",
        ["# 1. Identity", "# 2. Rules", "# 3. Approved business facts", "# 4. Business preferences", "# 5. Platform rules"],
        [PromptTemplate.BusinessName, PromptTemplate.BusinessFacts, PromptTemplate.AdditionalInstructions],
        3);
}

/// <summary>
/// A prompt template from <c>workflows/prompts/</c> (design D10), checked against its <see cref="PromptShape"/>: the
/// sections in order, each placeholder exactly once, and the platform section last, so tenant text can never follow it.
/// </summary>
public sealed partial record PromptTemplate
{
    public const string BusinessName = "{{business_name}}";
    public const string BusinessFacts = "{{business_facts}}";
    public const string Services = "{{services}}";
    public const string Menu = "{{menu}}";
    public const string AdditionalInstructions = "{{additional_instructions}}";

    /// <summary>The home-services section headings, in the required order (design D10).</summary>
    public static IReadOnlyList<string> Sections => PromptShape.HomeServices.Sections;

    private PromptTemplate(string text, PromptShape shape) => (Text, Shape) = (text, shape);

    public string Text { get; }

    public PromptShape Shape { get; }

    /// <summary>A home-services template.</summary>
    /// <exception cref="InvalidOperationException">The template breaks a rule above; the message says which.</exception>
    public static PromptTemplate Parse(string text) => Parse(text, PromptShape.HomeServices);

    /// <exception cref="InvalidOperationException">The template breaks a rule of its shape; the message says which.</exception>
    public static PromptTemplate Parse(string text, PromptShape shape)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(shape);
        var normalised = text.ReplaceLineEndings("\n");
        var errors = new List<string>();
        var sections = shape.Sections;

        var positions = sections.Select(heading => Headings().Matches(normalised).FirstOrDefault(m => m.Value.StartsWith(heading, StringComparison.Ordinal))?.Index ?? -1).ToList();
        for (var i = 0; i < sections.Count; i++)
        {
            if (positions[i] < 0)
            {
                errors.Add($"Missing section '{sections[i]}'.");
            }
            else if (i > 0 && positions[i - 1] >= 0 && positions[i] < positions[i - 1])
            {
                errors.Add($"Section '{sections[i]}' must come after '{sections[i - 1]}'.");
            }
        }

        if (Headings().Count(normalised) != sections.Count)
        {
            errors.Add($"The template must have exactly {sections.Count} top-level '# ' headings.");
        }

        foreach (var placeholder in shape.Placeholders)
        {
            var count = Regex.Count(normalised, Regex.Escape(placeholder));
            if (count == 0 || (placeholder != BusinessName && count != 1))
            {
                errors.Add($"Placeholder {placeholder} must appear {(placeholder == BusinessName ? "at least" : "exactly")} once.");
            }
        }

        var safety = positions[^1];
        if (safety >= 0 && normalised.IndexOf("{{", safety, StringComparison.Ordinal) >= 0)
        {
            errors.Add("The safety section must not contain placeholders: nothing from a tenant may follow it.");
        }

        var preferences = positions[shape.PreferencesSection];
        if (preferences >= 0 && normalised.IndexOf(AdditionalInstructions, StringComparison.Ordinal) is var at && at >= 0
            && (at < preferences || (safety >= 0 && at > safety)))
        {
            errors.Add($"{AdditionalInstructions} must be in '{sections[shape.PreferencesSection]}'.");
        }

        return errors.Count == 0
            ? new PromptTemplate(normalised, shape)
            : throw new InvalidOperationException($"Invalid {shape.Name} prompt template: " + string.Join(" ", errors));
    }

    [GeneratedRegex("^# [^\n]*", RegexOptions.Multiline)]
    private static partial Regex Headings();
}

/// <summary>
/// Fills the template from the tenant's approved configuration (design D10). Pure: everything it needs is passed in.
/// Tenant-written text (name, greeting, facts, guidance, preferences) is capped and quoted line by line, so it cannot
/// start a section of its own.
/// </summary>
public static partial class AssistantPromptBuilder
{
    /// <summary>Added before a greeting that does not say the caller is talking to an AI (voice-agent-integration spec).</summary>
    public const string DisclosureFormat = "Hi, you've reached the AI assistant for {0}.";

    /// <param name="now">The current time: the prompt then says today's date and the local time (found on a real test
    /// call: without them the assistant said "tomorrow is not available" and then offered tomorrow).</param>
    public static AssistantPrompt Build(
        PromptTemplate template, BusinessProfile profile, IReadOnlyList<TradeDefinition> offered, ProfileLimits limits, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(offered);
        ArgumentNullException.ThrowIfNull(limits);

        var name = OneLine(profile.BusinessName, limits.BusinessNameMaxLength);
        var greeting = SpokenGreeting(profile, limits);

        var system = template.Text
            .Replace(PromptTemplate.BusinessFacts, Facts(profile, limits, now), StringComparison.Ordinal)
            .Replace(PromptTemplate.Services, Services(offered), StringComparison.Ordinal)
            .Replace(PromptTemplate.AdditionalInstructions, Quoted(profile.AdditionalInstructions, limits.AdditionalInstructionsMaxLength, "(none)"), StringComparison.Ordinal)
            .Replace(PromptTemplate.BusinessName, name, StringComparison.Ordinal);

        return new AssistantPrompt(greeting, system);
    }

    /// <summary>
    /// The assistant's first words: the greeting, with the AI disclosure in front when it does not say it is an AI.
    /// <see cref="Build"/> uses it, and the settings page previews it (business-settings), so the two never differ.
    /// </summary>
    public static string SpokenGreeting(BusinessProfile profile, ProfileLimits limits)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(limits);

        var greeting = OneLine(profile.Greeting, limits.GreetingMaxLength);
        if (!profile.AnnounceAi)
        {
            // natural-greeting: only the business's own greeting; the prompt still says to answer honestly if asked.
            return greeting.Length > 0
                ? greeting
                : string.Format(CultureInfo.InvariantCulture, "Thanks for calling {0}. How can I help?", OneLine(profile.BusinessName, limits.BusinessNameMaxLength));
        }

        return DisclosesAi().IsMatch(greeting)
            ? greeting
            : string.Format(CultureInfo.InvariantCulture, DisclosureFormat, OneLine(profile.BusinessName, limits.BusinessNameMaxLength))
                + (greeting.Length > 0 ? " " + greeting : "");
    }

    private static string Facts(BusinessProfile profile, ProfileLimits limits, DateTimeOffset? now)
    {
        var facts = new StringBuilder();
        if (now is { } utc && TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var zone))
        {
            var local = TimeZoneInfo.ConvertTime(utc, zone);
            facts.Append("- Today is ").Append(local.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture))
                .Append("; the local time is ").Append(local.ToString("h:mm tt", CultureInfo.InvariantCulture))
                .AppendLine(". Use this for words such as today and tomorrow.");
        }

        facts
            .Append("- Business name: ").AppendLine(OneLine(profile.BusinessName, limits.BusinessNameMaxLength))
            .Append("- Opening hours (").Append(profile.TimeZone).Append(" time): ").AppendLine(Hours(profile.Hours))
            .Append("- Service area: ").AppendLine(OneLine(profile.ServiceAreaDescription, limits.ServiceAreaDescriptionMaxLength));
        if (profile.ServicedPostalCodes.Count > 0)
        {
            facts.Append("- Postal codes served: ").AppendLine(string.Join(", ", profile.ServicedPostalCodes.Take(limits.ServicedPostalCodesMaxCount)));
        }

        facts.AppendLine("- Tips the business has approved you to share (nothing else):")
            .Append(Quoted(profile.ApprovedGuidance, limits.ApprovedGuidanceMaxLength, "(none)"));
        return facts.ToString().TrimEnd();
    }

    internal static string Hours(IReadOnlyList<BusinessHours> hours)
    {
        if (hours.Count == 0)
        {
            return "none listed";
        }

        var days = Enum.GetValues<DayOfWeek>().Select(day => (Day: day, Open: hours.Where(h => h.Day == day).OrderBy(h => h.Opens).ToList()));
        return string.Join("; ", days.Select(d => $"{d.Day} " + (d.Open.Count == 0
            ? "closed"
            : string.Join(" and ", d.Open.Select(h => $"{h.Opens:HH\\:mm}-{h.Closes:HH\\:mm}")))));
    }

    private static string Services(IReadOnlyList<TradeDefinition> offered) =>
        offered.Count == 0
            ? "- (none)"
            : string.Join("\n", offered.Select(t => $"- {t.Trade}: " + string.Join("; ", t.Categories.Select(c => c.Label))));

    /// <summary>Capped, and every line prefixed with "> ", so tenant text reads as a quotation and can never be a heading.</summary>
    internal static string Quoted(string? text, int maxLength, string ifEmpty)
    {
        var trimmed = Cap(text, maxLength);
        var lines = trimmed.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return lines.Count == 0 ? "> " + ifEmpty : string.Join("\n", lines.Select(l => "> " + l));
    }

    internal static string OneLine(string? text, int maxLength) => Whitespace().Replace(Cap(text, maxLength), " ").Trim();

    private static string Cap(string? text, int maxLength)
    {
        var value = (text ?? "").Trim();
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    [GeneratedRegex(@"\b(AI|A\.I\.|artificial intelligence|virtual assistant)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DisclosesAi();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
