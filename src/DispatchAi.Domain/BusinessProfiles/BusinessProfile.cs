using System.Text.RegularExpressions;

namespace DispatchAi.Domain.BusinessProfiles;

/// <summary>Opening hours for one day of the week. A day without an entry is closed.</summary>
public sealed record BusinessHours(DayOfWeek Day, TimeOnly Opens, TimeOnly Closes);

/// <summary>Maximum lengths for free-text fields. The defaults come from the business-profile spec.</summary>
public sealed record BusinessProfileLimits(
    int BusinessNameMaxLength = 200,
    int ServiceAreaMaxLength = 500,
    int GreetingMaxLength = 300,
    int ApprovedGuidanceMaxLength = 2_000,
    int AdditionalInstructionsMaxLength = 1_000);

/// <summary>
/// A business's approved information. The assistant may only speak from these facts, so every field is validated
/// before it is stored.
/// </summary>
public sealed partial record BusinessProfile(
    string BusinessName,
    string TimeZoneId,
    IReadOnlyList<BusinessHours> WeeklyHours,
    string ServiceAreaDescription,
    IReadOnlyList<string> ServicedPostalCodes,
    IReadOnlyList<string> EnabledTrades,
    string Greeting,
    string ApprovedGuidance,
    string AdditionalInstructions)
{
    /// <summary>Returns every problem found; an empty list means the profile is valid.</summary>
    public IReadOnlyList<ValidationError> Validate(IReadOnlySet<string> supportedTrades, BusinessProfileLimits? limits = null)
    {
        limits ??= new BusinessProfileLimits();
        var errors = new List<ValidationError>();

        if (string.IsNullOrWhiteSpace(BusinessName))
        {
            errors.Add(new(nameof(BusinessName), "Business name is required."));
        }

        CheckLength(errors, nameof(BusinessName), BusinessName, limits.BusinessNameMaxLength);
        CheckLength(errors, nameof(ServiceAreaDescription), ServiceAreaDescription, limits.ServiceAreaMaxLength);
        CheckLength(errors, nameof(Greeting), Greeting, limits.GreetingMaxLength);
        CheckLength(errors, nameof(ApprovedGuidance), ApprovedGuidance, limits.ApprovedGuidanceMaxLength);
        CheckLength(errors, nameof(AdditionalInstructions), AdditionalInstructions, limits.AdditionalInstructionsMaxLength);

        // Only IANA ids such as "America/Chicago" are accepted. On Linux .NET can also resolve Windows ids
        // ("Central Standard Time"), but storing one form keeps every later time calculation unambiguous.
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(TimeZoneId ?? string.Empty, out var zone) || !zone.HasIanaId)
        {
            errors.Add(new(nameof(TimeZoneId), $"'{TimeZoneId}' is not a valid IANA time zone, for example 'America/Chicago'."));
        }

        foreach (var hours in WeeklyHours ?? [])
        {
            if (hours.Closes <= hours.Opens)
            {
                errors.Add(new(nameof(WeeklyHours), $"{hours.Day}: closing time {hours.Closes} must be after opening time {hours.Opens}."));
            }
        }

        foreach (var day in (WeeklyHours ?? []).GroupBy(h => h.Day).Where(g => g.Count() > 1))
        {
            errors.Add(new(nameof(WeeklyHours), $"{day.Key} is listed more than once."));
        }

        foreach (var code in ServicedPostalCodes ?? [])
        {
            if (!UsPostalCode().IsMatch(code))
            {
                errors.Add(new(nameof(ServicedPostalCodes), $"'{code}' is not a 5-digit US postal code."));
            }
        }

        if (EnabledTrades is null || EnabledTrades.Count == 0)
        {
            errors.Add(new(nameof(EnabledTrades), "At least one trade must be enabled."));
        }
        else
        {
            foreach (var trade in EnabledTrades.Where(t => !supportedTrades.Contains(t)))
            {
                errors.Add(new(nameof(EnabledTrades), $"'{trade}' is not a supported trade (no platform workflow definition)."));
            }

            if (EnabledTrades.Distinct(StringComparer.Ordinal).Count() != EnabledTrades.Count)
            {
                errors.Add(new(nameof(EnabledTrades), "A trade is listed more than once."));
            }
        }

        return errors;
    }

    private static void CheckLength(List<ValidationError> errors, string field, string? value, int max)
    {
        if (value is not null && value.Length > max)
        {
            errors.Add(new(field, $"Must be at most {max} characters (got {value.Length})."));
        }
    }

    [GeneratedRegex(@"^\d{5}$")]
    private static partial Regex UsPostalCode();
}
