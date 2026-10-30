using System.Text.RegularExpressions;
using DispatchAi.Domain.Validation;

namespace DispatchAi.Domain.Profiles;

public static partial class BusinessProfileValidator
{
    /// <param name="knownTrades">Trades that have a platform workflow definition.</param>
    /// <returns>All problems found; empty when the profile is valid.</returns>
    public static IReadOnlyList<ValidationError> Validate(BusinessProfile profile, IReadOnlySet<string> knownTrades, ProfileLimits limits)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var errors = new List<ValidationError>();

        RequiredText(errors, "businessName", profile.BusinessName, limits.BusinessNameMaxLength);
        RequiredText(errors, "greeting", profile.Greeting, limits.GreetingMaxLength);
        OptionalText(errors, "serviceAreaDescription", profile.ServiceAreaDescription, limits.ServiceAreaDescriptionMaxLength);
        OptionalText(errors, "approvedGuidance", profile.ApprovedGuidance, limits.ApprovedGuidanceMaxLength);
        OptionalText(errors, "additionalInstructions", profile.AdditionalInstructions, limits.AdditionalInstructionsMaxLength);

        if (!IsIanaTimeZone(profile.TimeZone))
        {
            errors.Add(new("timeZone", $"'{profile.TimeZone}' is not a known IANA time zone."));
        }

        ValidateHours(errors, profile.Hours ?? []);
        ValidatePostalCodes(errors, profile.ServicedPostalCodes ?? [], limits);
        ValidateTrades(errors, profile.EnabledTrades ?? [], knownTrades);

        return errors;
    }

    /// <summary>
    /// IANA ids only. Windows ids such as "Central Standard Time" also resolve on Windows hosts, so the id must also
    /// convert as an IANA id; this behaves the same on Windows and on Lambda (Linux).
    /// </summary>
    public static bool IsIanaTimeZone(string? timeZone) =>
        !string.IsNullOrWhiteSpace(timeZone)
        && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _)
        && TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZone, out _);

    private static void ValidateHours(List<ValidationError> errors, IReadOnlyList<BusinessHours> hours)
    {
        for (var i = 0; i < hours.Count; i++)
        {
            var h = hours[i];
            if (!Enum.IsDefined(h.Day))
            {
                errors.Add(new($"hours[{i}]", $"'{h.Day}' is not a day of the week."));
            }
            else if (h.Closes <= h.Opens)
            {
                errors.Add(new($"hours[{i}]", $"{h.Day} closes at {h.Closes:HH\\:mm}, which is not after it opens at {h.Opens:HH\\:mm}."));
            }
        }

        foreach (var day in hours.Where(h => h.Closes > h.Opens).GroupBy(h => h.Day))
        {
            var ordered = day.OrderBy(h => h.Opens).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Opens < ordered[i - 1].Closes)
                {
                    errors.Add(new("hours", $"{day.Key} has overlapping intervals."));
                    break;
                }
            }
        }
    }

    private static void ValidatePostalCodes(List<ValidationError> errors, IReadOnlyList<string> codes, ProfileLimits limits)
    {
        if (codes.Count > limits.ServicedPostalCodesMaxCount)
        {
            errors.Add(new("servicedPostalCodes", $"At most {limits.ServicedPostalCodesMaxCount} postal codes are allowed."));
        }

        foreach (var code in codes.Where(c => c is null || !PostalCodePattern().IsMatch(c)))
        {
            errors.Add(new("servicedPostalCodes", $"'{code}' is not a valid postal code."));
        }
    }

    private static void ValidateTrades(List<ValidationError> errors, IReadOnlyList<string> trades, IReadOnlySet<string> knownTrades)
    {
        if (trades.Count == 0)
        {
            errors.Add(new("enabledTrades", "At least one trade must be enabled."));
        }

        foreach (var trade in trades.Where(t => !knownTrades.Contains(t)))
        {
            errors.Add(new("enabledTrades", $"'{trade}' has no platform workflow definition."));
        }

        if (trades.Distinct(StringComparer.Ordinal).Count() != trades.Count)
        {
            errors.Add(new("enabledTrades", "A trade is listed more than once."));
        }
    }

    private static void RequiredText(List<ValidationError> errors, string field, string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new(field, "Required."));
            return;
        }

        OptionalText(errors, field, value, maxLength);
    }

    private static void OptionalText(List<ValidationError> errors, string field, string? value, int maxLength)
    {
        if (value is not null && value.Length > maxLength)
        {
            errors.Add(new(field, $"Must be at most {maxLength} characters (was {value.Length})."));
        }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9 -]{1,9}$")]
    private static partial Regex PostalCodePattern();
}
