using System.Globalization;
using DispatchAi.Application.Assistant;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Validation;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Profiles;

/// <summary>The business profile as the settings page edits it (business-settings design S2). Times are <c>HH:mm</c>.</summary>
public sealed record BusinessSettings(
    string? BusinessName,
    string? TimeZone,
    IReadOnlyList<SettingsHours>? Hours,
    string? ServiceAreaDescription,
    IReadOnlyList<string>? ServicedPostalCodes,
    string? Greeting,
    string? ApprovedGuidance,
    string? AdditionalInstructions,
    IReadOnlyList<string>? EnabledTrades,
    IReadOnlyList<string>? NotificationEmails,
    string? TransferNumber,
    IReadOnlyList<SettingsHours>? TransferHours,
    BusinessType? BusinessType = null,
    OrderingSettings? Ordering = null,
    bool? AnnounceAi = null);

public sealed record SettingsHours(DayOfWeek Day, string Opens, string Closes);

public sealed record SettingsLimits(
    int BusinessName, int Greeting, int ServiceAreaDescription, int ApprovedGuidance, int AdditionalInstructions, int ServicedPostalCodes, int NotificationEmails);

/// <param name="UpdatedBy"><c>self</c>, <c>other</c>, <c>platform</c> (the admin area), or null when last written by the seed
/// command: never another member's or an admin's id.</param>
/// <param name="GreetingAsSpoken">The assistant's first words with these settings.</param>
public sealed record SettingsView(
    long Version,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedBy,
    string GreetingAsSpoken,
    SettingsLimits Limits,
    IReadOnlyList<string> AvailableTrades,
    BusinessSettings Settings);

public abstract record SettingsSaveResult
{
    public sealed record Saved(SettingsView View, IReadOnlyList<string> ChangedFields) : SettingsSaveResult;

    public sealed record Invalid(IReadOnlyList<ValidationError> Errors) : SettingsSaveResult;

    /// <summary>Someone saved since the version the save was based on; nothing was stored.</summary>
    public sealed record Conflict(SettingsView Current) : SettingsSaveResult;

    /// <summary>The tenant has no profile yet (never seeded).</summary>
    public sealed record NotFound : SettingsSaveResult;
}

/// <summary>
/// Viewing and saving the current tenant's settings (business-settings spec, design S3): the save is validated as
/// seeding is, and never overwrites a newer version.
/// </summary>
public sealed partial class BusinessSettingsService(
    IBusinessProfileStore store, ITradeCatalog trades, ProfileLimits limits, ITenantContext tenant, ILogger<BusinessSettingsService> logger)
{
    private const string TimeFormat = "HH:mm";

    /// <summary>
    /// Saves made from the admin area are recorded as <c>platform:{admin sub}</c> (tenant-onboarding design O3), and
    /// members see them as made by "the platform".
    /// </summary>
    public const string PlatformUserPrefix = "platform:";

    public async Task<SettingsView?> GetAsync(string userId, CancellationToken cancellationToken = default) =>
        await store.GetSavedAsync(cancellationToken) is { } saved ? View(saved, userId) : null;

    public async Task<SettingsSaveResult> SaveAsync(long basedOnVersion, BusinessSettings settings, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (await store.GetSavedAsync(cancellationToken) is not { } current)
        {
            return new SettingsSaveResult.NotFound();
        }

        if (current.Version != basedOnVersion)
        {
            return new SettingsSaveResult.Conflict(View(current, userId));
        }

        // A malformed time is reported alone: the profile cannot be built to validate the rest.
        var (profile, timeErrors) = ToProfile(settings, current.Profile.BusinessType, current.Profile.Ordering, current.Profile.AnnounceAi);
        var errors = timeErrors.Count > 0 ? timeErrors : BusinessProfileValidator.Validate(profile, trades.KnownTrades, limits);
        if (errors.Count > 0)
        {
            return new SettingsSaveResult.Invalid(errors);
        }

        SavedProfile saved;
        try
        {
            saved = await store.ReplaceAsync(profile, basedOnVersion, userId, cancellationToken);
        }
        catch (ProfileVersionConflictException)
        {
            // Saved by someone else between the read and the write: the store's condition caught it.
            return await store.GetSavedAsync(cancellationToken) is { } latest
                ? new SettingsSaveResult.Conflict(View(latest, userId))
                : new SettingsSaveResult.NotFound();
        }

        var changed = ChangedFields(current.Profile, profile);
        LogSaved(logger, tenant.TenantId, userId, saved.Version, string.Join(", ", changed));
        return new SettingsSaveResult.Saved(View(saved, userId), changed);
    }

    private SettingsView View(SavedProfile saved, string userId) => new(
        saved.Version,
        saved.UpdatedAtUtc,
        saved.UpdatedBy is null ? null : saved.UpdatedBy == userId ? "self" : saved.UpdatedBy.StartsWith(PlatformUserPrefix, StringComparison.Ordinal) ? "platform" : "other",
        AssistantPromptBuilder.SpokenGreeting(saved.Profile, limits),
        new SettingsLimits(
            limits.BusinessNameMaxLength, limits.GreetingMaxLength, limits.ServiceAreaDescriptionMaxLength, limits.ApprovedGuidanceMaxLength,
            limits.AdditionalInstructionsMaxLength, limits.ServicedPostalCodesMaxCount, BusinessProfileValidator.MaxNotificationEmails),
        [.. trades.KnownTrades.Order(StringComparer.Ordinal)],
        ToSettings(saved.Profile));

    private static BusinessSettings ToSettings(BusinessProfile p) => new(
        p.BusinessName, p.TimeZone, Hours(p.Hours), p.ServiceAreaDescription, p.ServicedPostalCodes, p.Greeting, p.ApprovedGuidance,
        p.AdditionalInstructions, p.EnabledTrades, p.NotificationEmails, p.TransferNumber, p.TransferHours is null ? null : Hours(p.TransferHours),
        p.BusinessType,
        p.Ordering,
        p.AnnounceAi);

    private static List<SettingsHours> Hours(IReadOnlyList<BusinessHours> hours) =>
        [.. hours.Select(h => new SettingsHours(h.Day, h.Opens.ToString(TimeFormat, CultureInfo.InvariantCulture), h.Closes.ToString(TimeFormat, CultureInfo.InvariantCulture)))];

    /// <summary>
    /// Trims text and drops blank list entries; a time that is not <c>HH:mm</c> is an error on its interval. The type is
    /// the stored one: it is fixed after creation (business-types design B1), so naming another is an error.
    /// </summary>
    /// <param name="storedOrdering">Kept when the save leaves <c>ordering</c> out, so a save that does not know it (an
    /// older page, or one that only changes the greeting) never resets the tax rate and order limits.</param>
    private static (BusinessProfile Profile, List<ValidationError> Errors) ToProfile(BusinessSettings s, BusinessType type, OrderingSettings? storedOrdering, bool storedAnnounceAi)
    {
        var errors = new List<ValidationError>();
        if (s.BusinessType is { } requested && requested != type)
        {
            errors.Add(new("businessType", "The business type cannot be changed. Create a new business for another type."));
        }

        var transfer = s.TransferNumber?.Trim();
        var profile = new BusinessProfile(
            (s.BusinessName ?? "").Trim(),
            (s.TimeZone ?? "").Trim(),
            Intervals(s.Hours ?? [], "hours", errors),
            (s.ServiceAreaDescription ?? "").Trim(),
            List(s.ServicedPostalCodes),
            (s.Greeting ?? "").Trim(),
            (s.ApprovedGuidance ?? "").Trim(),
            (s.AdditionalInstructions ?? "").Trim(),
            List(s.EnabledTrades))
        {
            NotificationEmails = List(s.NotificationEmails),
            TransferNumber = string.IsNullOrEmpty(transfer) ? null : transfer,
            TransferHours = s.TransferHours is null ? null : Intervals(s.TransferHours, "transferHours", errors),
            BusinessType = type,
            Ordering = s.Ordering ?? storedOrdering,
            AnnounceAi = s.AnnounceAi ?? storedAnnounceAi, // left out by an older page: kept
        };
        return (profile, errors);
    }

    private static List<BusinessHours> Intervals(IReadOnlyList<SettingsHours> hours, string field, List<ValidationError> errors)
    {
        var result = new List<BusinessHours>();
        for (var i = 0; i < hours.Count; i++)
        {
            var h = hours[i];
            if (Time(h.Opens) is { } opens && Time(h.Closes) is { } closes)
            {
                result.Add(new(h.Day, opens, closes));
            }
            else
            {
                errors.Add(new($"{field}[{i}]", "Times must be in the form HH:mm, for example 08:30."));
            }
        }

        return result;
    }

    private static TimeOnly? Time(string? text) =>
        TimeOnly.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private static List<string> List(IReadOnlyList<string>? values) =>
        [.. (values ?? []).Select(v => (v ?? "").Trim()).Where(v => v.Length > 0)];

    /// <summary>The top-level fields that differ, by name only: values are business or personal data and never logged.</summary>
    private static List<string> ChangedFields(BusinessProfile before, BusinessProfile after)
    {
        var changed = new List<string>();
        void Check(string name, bool same)
        {
            if (!same)
            {
                changed.Add(name);
            }
        }

        Check("businessName", before.BusinessName == after.BusinessName);
        Check("timeZone", before.TimeZone == after.TimeZone);
        Check("hours", before.Hours.SequenceEqual(after.Hours));
        Check("serviceAreaDescription", before.ServiceAreaDescription == after.ServiceAreaDescription);
        Check("servicedPostalCodes", before.ServicedPostalCodes.SequenceEqual(after.ServicedPostalCodes));
        Check("greeting", before.Greeting == after.Greeting);
        Check("approvedGuidance", before.ApprovedGuidance == after.ApprovedGuidance);
        Check("additionalInstructions", before.AdditionalInstructions == after.AdditionalInstructions);
        Check("enabledTrades", before.EnabledTrades.SequenceEqual(after.EnabledTrades));
        Check("notificationEmails", before.NotificationEmails.SequenceEqual(after.NotificationEmails));
        Check("transferNumber", before.TransferNumber == after.TransferNumber);
        Check("ordering", before.Ordering == after.Ordering);
        Check("announceAi", before.AnnounceAi == after.AnnounceAi);
        Check("transferHours", before.TransferHours is null ? after.TransferHours is null : after.TransferHours?.SequenceEqual(before.TransferHours) == true);
        return changed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings saved for tenant {TenantId} by {UserId}: version {Version}, changed {Fields}")]
    private static partial void LogSaved(ILogger logger, string tenantId, string userId, long version, string fields);
}
