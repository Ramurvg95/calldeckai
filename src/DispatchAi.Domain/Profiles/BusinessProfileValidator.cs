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

        ValidateHours(errors, "hours", profile.Hours ?? []);
        ValidatePostalCodes(errors, profile.ServicedPostalCodes ?? [], limits);
        switch (profile.BusinessType)
        {
            case BusinessType.HomeServices:
                ValidateTrades(errors, profile.EnabledTrades ?? [], knownTrades);
                break;
            case BusinessType.Restaurant:
                if ((profile.EnabledTrades ?? []).Count > 0)
                {
                    errors.Add(new("enabledTrades", "Restaurants have no trades."));
                }

                break;
            default:
                errors.Add(new("businessType", $"'{profile.BusinessType}' is not a business type."));
                break;
        }

        ValidateNotificationEmails(errors, profile.NotificationEmails ?? []);
        if (profile.TransferNumber is { } transfer && !E164Pattern().IsMatch(transfer))
        {
            errors.Add(new("transferNumber", $"'{transfer}' is not an E.164 phone number such as +12175550199."));
        }

        if (profile.Ordering is { } ordering)
        {
            if (profile.BusinessType != BusinessType.Restaurant)
            {
                errors.Add(new("ordering", "Only restaurants take phone orders."));
            }
            else
            {
                ValidateOrdering(errors, ordering);
            }
        }

        if (profile.TransferHours is { } transferHours)
        {
            ValidateHours(errors, "transferHours", transferHours);
        }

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

    /// <summary>Opening intervals: real days, closing after opening, no overlaps. Shared with menu item hours.</summary>
    internal static void ValidateHours(List<ValidationError> errors, string field, IReadOnlyList<BusinessHours> hours)
    {
        for (var i = 0; i < hours.Count; i++)
        {
            var h = hours[i];
            if (!Enum.IsDefined(h.Day))
            {
                errors.Add(new($"{field}[{i}]", $"'{h.Day}' is not a day of the week."));
            }
            else if (h.Closes <= h.Opens)
            {
                errors.Add(new($"{field}[{i}]", $"{h.Day} closes at {h.Closes:HH\\:mm}, which is not after it opens at {h.Opens:HH\\:mm}."));
            }
        }

        foreach (var day in hours.Where(h => h.Closes > h.Opens).GroupBy(h => h.Day))
        {
            var ordered = day.OrderBy(h => h.Opens).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Opens < ordered[i - 1].Closes)
                {
                    errors.Add(new(field, $"{day.Key} has overlapping intervals."));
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

    public const int MaxNotificationEmails = 5;

    /// <summary>0–5 addresses, each of at most 254 characters with one "@", no duplicates whatever their case.</summary>
    private static void ValidateNotificationEmails(List<ValidationError> errors, IReadOnlyList<string> emails)
    {
        if (emails.Count > MaxNotificationEmails)
        {
            errors.Add(new("notificationEmails", $"At most {MaxNotificationEmails} notification addresses are allowed."));
        }

        foreach (var email in emails.Where(e => e is null || e.Length > 254 || !EmailPattern().IsMatch(e)))
        {
            errors.Add(new("notificationEmails", $"'{email}' is not a valid email address."));
        }

        if (emails.Where(e => e is not null).Distinct(StringComparer.OrdinalIgnoreCase).Count() != emails.Count(e => e is not null))
        {
            errors.Add(new("notificationEmails", "An address is listed more than once."));
        }
    }

    private static void ValidateOrdering(List<ValidationError> errors, OrderingSettings o)
    {
        void Range(string field, long value, long min, long max, string text)
        {
            if (value < min || value > max)
            {
                errors.Add(new($"ordering.{field}", text));
            }
        }

        Range("taxRateBasisPoints", o.TaxRateBasisPoints, 0, 2000, "The tax rate must be from 0% to 20%.");
        Range("prepMinutes", o.PrepMinutes, 5, 180, "The preparation time must be from 5 to 180 minutes.");
        Range("lastOrderMinutesBeforeClose", o.LastOrderMinutesBeforeClose, 0, 120, "The last order must be from 0 to 120 minutes before closing.");
        Range("maxItems", o.MaxItems, 1, 100, "The largest phone order must be from 1 to 100 items.");
        Range("maxTotalCents", o.MaxTotalCents, 1_000, 500_000, "The largest phone order must be from $10 to $5,000.");
    }

    /// <summary>The address rule for alert addresses and invitations.</summary>
    public static bool IsEmail(string? email) => email is not null && email.Length <= 254 && EmailPattern().IsMatch(email);

    // Deliberately simple: one "@", no spaces, a dot in the domain. The mail service is the final judge.
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    // "+", a country code that does not start with 0, 8 to 15 digits in all (ITU-T E.164).
    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$")]
    private static partial Regex E164Pattern();
}
