using System.Globalization;
using System.Text;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Notifications;

/// <summary>What is known about a call when its alerts are decided: read fresh from storage by the caller.</summary>
/// <param name="Summary">The intake's service summary (urgency, category, technician summary, escalation rule).</param>
/// <param name="CallerNumber">The caller ID from the call metadata, used when there is no lead.</param>
/// <param name="Lead">The call's linked lead, if any (for an escalated call, its life-safety lead).</param>
/// <param name="Appointment">The call's confirmed booking, if any.</param>
public sealed record CallAlertFacts(
    string ConversationId,
    BusinessProfile Profile,
    ServiceSummary Summary,
    string? CallerNumber,
    Lead? Lead,
    Appointment? Appointment);

/// <summary>Settings for business alerts (design N3, N4).</summary>
public sealed record NotificationSettings
{
    /// <summary>The dashboard's public address; the email links to <c>{base}/conversations/{id}</c>. None: no link.</summary>
    public string? DashboardBaseUrl { get; init; }

    /// <summary>Each in-call send's own timeout, inside the tool's budget.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>How long a claim holds a notification before another attempt may take it over.</summary>
    public TimeSpan Lease { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>Which alerts a call should have (design N3) and what they say (design N4). Pure.</summary>
public static class CallAlerts
{
    /// <summary>
    /// An escalated call has only its safety alert; otherwise an urgent callback request and an urgent booking each
    /// have one. <c>soon</c> and <c>routine</c> are never emailed.
    /// </summary>
    public static IReadOnlyList<NotificationKind> Expected(CallAlertFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Summary.EscalatedRuleId is not null)
        {
            return [NotificationKind.Safety];
        }

        var kinds = new List<NotificationKind>();
        if (facts.Lead?.Urgency == UrgencyLevel.Urgent)
        {
            kinds.Add(NotificationKind.UrgentCallback);
        }

        if (facts.Appointment is not null && facts.Summary.Urgency == UrgencyLevel.Urgent)
        {
            kinds.Add(NotificationKind.UrgentBooking);
        }

        return kinds;
    }

    /// <summary>The message to the tenant's addresses. It holds caller details by design: never log it.</summary>
    public static EmailMessage Compose(NotificationKind kind, CallAlertFacts facts, NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(settings);
        var business = facts.Profile.BusinessName;
        var problem = facts.Summary.CategoryLabel ?? "problem not identified";
        var callback = facts.Lead?.Phone ?? facts.Appointment?.CustomerPhone ?? facts.CallerNumber;
        var name = facts.Lead?.Name ?? facts.Appointment?.CustomerName;
        var address = facts.Appointment?.ServiceAddress ?? facts.Lead?.ServiceAddress;
        var body = new StringBuilder();
        string subject;

        switch (kind)
        {
            case NotificationKind.Safety:
                var hazard = Hazard(facts.Summary.EscalatedRuleId);
                subject = $"[SAFETY] {hazard}: call back now - {business}";
                body.AppendLine(CultureInfo.InvariantCulture, $"A caller reported a possible safety hazard ({hazard.ToLowerInvariant()}).");
                body.AppendLine("The assistant gave the safety instructions and ended the call. Call the customer back now.");
                break;

            case NotificationKind.UrgentCallback:
                subject = $"[URGENT] Callback request: {problem} - {business}";
                body.AppendLine("A caller with an urgent problem asked for a callback. No callback time was promised.");
                break;

            case NotificationKind.UrgentBooking:
                var start = facts.Appointment?.StartUtc ?? throw new ArgumentException("An urgent booking alert needs the appointment.", nameof(facts));
                var local = TimeZoneInfo.ConvertTime(start, TimeZoneInfo.FindSystemTimeZoneById(facts.Profile.TimeZone));
                subject = $"[URGENT] Booking: {problem}, {local.ToString(local.Minute == 0 ? "ddd h tt" : "ddd h:mm tt", CultureInfo.InvariantCulture)} - {business}";
                body.AppendLine("A caller with an urgent problem booked an appointment.");
                body.AppendLine(CultureInfo.InvariantCulture, $"Booked for: {SlotCalculator.Spoken(local)} ({facts.Profile.TimeZone})");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        body.AppendLine();
        body.AppendLine(CultureInfo.InvariantCulture, $"Problem: {problem}");
        body.AppendLine(CultureInfo.InvariantCulture, $"Summary (as reported by the customer): {facts.Summary.TechnicianSummary}");
        if (name is { Length: > 0 })
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"Name: {name}");
        }

        body.AppendLine(CultureInfo.InvariantCulture, $"Callback number: {callback ?? "not known (no caller ID)"}");
        if (address is { Length: > 0 })
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"Address: {address}");
        }

        if (settings.DashboardBaseUrl is { Length: > 0 } dashboard)
        {
            body.AppendLine();
            body.AppendLine(CultureInfo.InvariantCulture, $"Open the call: {dashboard.TrimEnd('/')}/conversations/{Uri.EscapeDataString(facts.ConversationId)}");
        }

        return new EmailMessage(facts.Profile.NotificationEmails, subject, body.ToString());
    }

    /// <summary>The safety rule in words, for example <c>gas_odor</c> → "Gas odor".</summary>
    public static string Hazard(string? ruleId) => ruleId switch
    {
        "gas_odor" => "Gas odor",
        "carbon_monoxide" => "Carbon monoxide",
        "fire_smoke" => "Fire or smoke",
        "electric_shock" => "Electric shock",
        "exposed_live_wiring" => "Exposed live wiring",
        "electrical_arcing" => "Electrical arcing",
        "water_electrical_contact" => "Water near electrics",
        { Length: > 0 } other => char.ToUpperInvariant(other[0]) + other[1..].Replace('_', ' '),
        _ => "Safety hazard",
    };
}
