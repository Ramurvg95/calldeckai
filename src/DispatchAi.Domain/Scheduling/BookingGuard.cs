using System.Text.RegularExpressions;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Scheduling;

/// <summary>Why availability or booking was refused. Nothing was read from or written to the schedule.</summary>
public abstract record BookingRefusal;

/// <summary>The call is escalated for safety: read the script again instead (call-safety spec).</summary>
public sealed record RefusedForSafety(string RuleId, string Script) : BookingRefusal;

/// <summary>The caller's problem has not been matched to a category yet.</summary>
public sealed record RefusedProblemNotIdentified : BookingRefusal;

/// <summary>Intake still has questions; ask <see cref="NextQuestion"/> next.</summary>
public sealed record RefusedIntakeIncomplete(QuestionDefinition NextQuestion) : BookingRefusal;

/// <summary>Intake is complete but this category is not booked: take <see cref="NextAction"/> instead.</summary>
public sealed record RefusedNotBookable(BookingPolicy NextAction) : BookingRefusal;

/// <summary>The address is not in a serviced postal code.</summary>
public sealed record RefusedOutsideServiceArea(string PostalCode) : BookingRefusal;

/// <summary>The address has no recognisable postal code, so the service area cannot be checked.</summary>
public sealed record RefusedPostalCodeMissing : BookingRefusal;

/// <summary>
/// The pre-conditions for offering or booking a slot (scheduling spec, design D8), checked before any schedule access.
/// Pure: the session state, the effective category and the profile are inputs.
/// </summary>
public static partial class BookingGuard
{
    /// <summary>
    /// Null when intake allows booking: not escalated, problem identified, every applicable required question
    /// (including the tenant's booking questions) answered, and the category's next action is <c>offer_booking</c>.
    /// </summary>
    /// <param name="category">The session's category in the tenant's effective definition; null if not identified.</param>
    public static BookingRefusal? CheckIntake(IntakeState state, CategoryDefinition? category, SafetyRuleSet safetyRules)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(safetyRules);

        // Safety first, regardless of anything else in the request.
        if (state.EscalatedRuleId is { } ruleId)
        {
            var rule = safetyRules.Rules.Single(r => r.Id == ruleId);
            return new RefusedForSafety(rule.Id, safetyRules.Scripts[rule.ScriptId]);
        }

        if (state.CategoryId is null || category is null || category.Id != state.CategoryId)
        {
            return new RefusedProblemNotIdentified();
        }

        // The engine with no new answers says exactly what intake would do next.
        return IntakeEngine.Apply(category, state, new IntakeUpdate(null, [])).Result switch
        {
            AskResult ask => new RefusedIntakeIncomplete(ask.Question),
            CompleteResult { Next: BookingPolicy.OfferBooking } => null,
            CompleteResult complete => new RefusedNotBookable(complete.Next),
            var other => throw new InvalidOperationException($"Unexpected intake result {other.GetType().Name}."),
        };
    }

    /// <summary>
    /// Null when the address is in the service area: it contains one of the profile's serviced postal codes as a whole
    /// word (so a ZIP+4 matches its ZIP). A profile with no serviced postal codes has no service-area restriction.
    /// </summary>
    public static BookingRefusal? CheckServiceArea(BusinessProfile profile, string? address)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var served = profile.ServicedPostalCodes ?? [];
        if (served.Count == 0 || served.Any(code => PhraseMatcher.Contains(address, code)))
        {
            return null;
        }

        return UsZip().Match(address ?? "") is { Success: true } zip
            ? new RefusedOutsideServiceArea(zip.Groups["zip"].Value)
            : new RefusedPostalCodeMissing();
    }

    [GeneratedRegex(@"\b(?<zip>\d{5})(?:-\d{4})?\b")]
    private static partial Regex UsZip();
}
