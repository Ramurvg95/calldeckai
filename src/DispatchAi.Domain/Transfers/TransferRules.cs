using DispatchAi.Domain.Profiles;

namespace DispatchAi.Domain.Transfers;

/// <summary>Why a caller is not connected to a person (live-transfer design X2), in the order the rules run.</summary>
public enum TransferRefusal
{
    /// <summary>The call was escalated for safety: the escalation script stands and the call ends.</summary>
    SafetyEscalated,

    /// <summary>This call already had a transfer attempt: at most one per call.</summary>
    AlreadyAttempted,

    /// <summary>The business has no transfer number.</summary>
    NoTransferNumber,

    /// <summary>It is outside the business's transfer hours (its opening hours unless set separately).</summary>
    OutsideHours,
}

public abstract record TransferDecision;

/// <param name="Number">Always the profile's number, in E.164: never anything from the tool arguments.</param>
public sealed record TransferAllowed(string Number) : TransferDecision;

public sealed record TransferRefused(TransferRefusal Reason) : TransferDecision;

/// <summary>Whether a call may be transferred to a person right now (design X2). Pure: stored data and the time only.</summary>
public static class TransferRules
{
    public static TransferDecision Decide(BusinessProfile profile, bool escalated, bool alreadyAttempted, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (escalated)
        {
            return new TransferRefused(TransferRefusal.SafetyEscalated);
        }

        if (alreadyAttempted)
        {
            return new TransferRefused(TransferRefusal.AlreadyAttempted);
        }

        if (profile.TransferNumber is not { Length: > 0 } number)
        {
            return new TransferRefused(TransferRefusal.NoTransferNumber);
        }

        return IsWithin(profile.TransferHours ?? profile.Hours, TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone), nowUtc)
            ? new TransferAllowed(number)
            : new TransferRefused(TransferRefusal.OutsideHours);
    }

    /// <summary>True when the local wall-clock time falls in an interval: opening time included, closing time not.</summary>
    public static bool IsWithin(IReadOnlyList<BusinessHours> hours, TimeZoneInfo zone, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(hours);
        var local = TimeZoneInfo.ConvertTime(nowUtc, zone);
        var time = TimeOnly.FromDateTime(local.DateTime);
        return hours.Any(h => h.Day == local.DayOfWeek && h.Opens <= time && time < h.Closes);
    }
}
