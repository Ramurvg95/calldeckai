using DispatchAi.Application.Conversations;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.UnitTests.Notifications;

/// <summary>Notifications task 2.1: which alerts a call has (design N3) and what each says (design N4).</summary>
public sealed class CallAlertsTests
{
    private const string Transcript = "I smell gas in the kitchen";

    private static readonly NotificationSettings Settings = new() { DashboardBaseUrl = "https://dash.example.com/" };

    private static readonly BusinessProfile Profile =
        new BusinessProfile("Main Street Plumbing", "America/Chicago", [], "", [], "Hi", "", "", ["plumbing"])
        {
            NotificationEmails = ["owner@example.com", "office@example.com"],
        };

    private static ServiceSummary Summary(UrgencyLevel? urgency, string? ruleId = null, string? label = "Active water leak") =>
        new("plumbing", "active_leak", label, urgency, ruleId is null ? [] : [SummaryBuilder.LifeSafetyFlag], ruleId, [], [],
            "Customer reports an active water leak under the kitchen sink; water is still flowing.");

    private static Lead Lead(UrgencyLevel? urgency, string? phone = "+12175550123", string? name = "Ram Patel", string? address = null) =>
        new("lead-1", name, phone, false, address, null, "plumbing", "active_leak", urgency, [], Summary(urgency), "call-1", DateTimeOffset.UnixEpoch);

    // Tuesday 2026-11-10 14:00 in Chicago (UTC-6).
    private static Appointment Appointment() =>
        new("appt-1", "default", new(2026, 11, 10, 20, 0, 0, TimeSpan.Zero), new(2026, 11, 10, 22, 0, 0, TimeSpan.Zero),
            "Ram Patel", "+12175550123", "12 Oak St, Springfield IL 62701", "call-1", AppointmentStatus.Confirmed, DateTimeOffset.UnixEpoch);

    private static IEnumerable<NotificationKind> Emails(CallAlertFacts facts) => CallAlerts.Expected(facts).Where(k => !CallAlerts.IsText(k));

    private static CallAlertFacts Facts(ServiceSummary summary, Lead? lead = null, Appointment? appointment = null, string? callerNumber = "+12175550999") =>
        new("call-1", Profile, summary, callerNumber, lead, appointment);

    [Fact]
    public void Escalated_call_has_only_the_safety_alert()
    {
        var facts = Facts(Summary(UrgencyLevel.Urgent, "gas_odor"), Lead(UrgencyLevel.Urgent), Appointment());

        Assert.Equal([NotificationKind.Safety], CallAlerts.Expected(facts));
    }

    [Theory]
    [InlineData(UrgencyLevel.Urgent, true)]
    [InlineData(UrgencyLevel.Soon, false)]
    [InlineData(UrgencyLevel.Routine, false)]
    public void Only_urgent_callbacks_and_bookings_are_emailed(UrgencyLevel urgency, bool emailed)
    {
        Assert.Equal(emailed ? [NotificationKind.UrgentCallback] : [], Emails(Facts(Summary(urgency), Lead(urgency))));
        Assert.Equal(emailed ? [NotificationKind.UrgentBooking] : [], Emails(Facts(Summary(urgency), appointment: Appointment())));
    }

    [Fact]
    public void Call_with_nothing_urgent_has_no_alerts()
    {
        Assert.Empty(CallAlerts.Expected(Facts(Summary(null))));
    }

    [Fact]
    public void Safety_message_names_the_rule_the_callback_number_and_the_call()
    {
        var message = CallAlerts.Compose(NotificationKind.Safety, Facts(Summary(UrgencyLevel.Urgent, "gas_odor", label: null), Lead(UrgencyLevel.Urgent, name: null)), Settings);

        Assert.Equal(["owner@example.com", "office@example.com"], message.To);
        Assert.Equal("[SAFETY] Gas odor: call back now - Main Street Plumbing", message.Subject);
        Assert.Contains("possible safety hazard (gas odor)", message.Body, StringComparison.Ordinal);
        Assert.Contains("Callback number: +12175550123", message.Body, StringComparison.Ordinal);
        Assert.Contains("Problem: problem not identified", message.Body, StringComparison.Ordinal);
        Assert.Contains("Open the call: https://dash.example.com/conversations/call-1", message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Safety_message_without_a_lead_uses_the_caller_id_and_says_when_there_is_none()
    {
        var summary = Summary(UrgencyLevel.Urgent, "carbon_monoxide");

        Assert.Contains("Callback number: +12175550999", CallAlerts.Compose(NotificationKind.Safety, Facts(summary), Settings).Body, StringComparison.Ordinal);
        Assert.Contains("Callback number: not known (no caller ID)", CallAlerts.Compose(NotificationKind.Safety, Facts(summary, callerNumber: null), Settings).Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Urgent_callback_message_has_the_callback_number_and_promises_no_time()
    {
        var message = CallAlerts.Compose(NotificationKind.UrgentCallback, Facts(Summary(UrgencyLevel.Urgent), Lead(UrgencyLevel.Urgent, address: "12 Oak St")), Settings);

        Assert.Equal("[URGENT] Callback request: Active water leak - Main Street Plumbing", message.Subject);
        Assert.Contains("Callback number: +12175550123", message.Body, StringComparison.Ordinal);
        Assert.Contains("Name: Ram Patel", message.Body, StringComparison.Ordinal);
        Assert.Contains("Address: 12 Oak St", message.Body, StringComparison.Ordinal);
        Assert.Contains("No callback time was promised.", message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Urgent_booking_message_has_the_local_time_and_the_service_address()
    {
        var message = CallAlerts.Compose(NotificationKind.UrgentBooking, Facts(Summary(UrgencyLevel.Urgent), appointment: Appointment()), Settings);

        Assert.Equal("[URGENT] Booking: Active water leak, Tue 2 PM - Main Street Plumbing", message.Subject);
        Assert.Contains("Booked for: Tuesday, November 10 at 2 PM (America/Chicago)", message.Body, StringComparison.Ordinal);
        Assert.Contains("Address: 12 Oak St, Springfield IL 62701", message.Body, StringComparison.Ordinal);
        Assert.Contains("Callback number: +12175550123", message.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Messages_carry_the_summary_marked_as_reported_and_no_transcript_or_prices()
    {
        foreach (var kind in Enum.GetValues<NotificationKind>().Where(k => !CallAlerts.IsText(k)))
        {
            var summary = kind == NotificationKind.Safety ? Summary(UrgencyLevel.Urgent, "gas_odor") : Summary(UrgencyLevel.Urgent);
            var body = CallAlerts.Compose(kind, Facts(summary, Lead(UrgencyLevel.Urgent), Appointment()), Settings).Body;

            Assert.Contains("Summary (as reported by the customer): Customer reports an active water leak", body, StringComparison.Ordinal);
            Assert.DoesNotContain(Transcript, body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("$", body, StringComparison.Ordinal);
            Assert.DoesNotContain("recording", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void No_dashboard_address_means_no_link()
    {
        var body = CallAlerts.Compose(NotificationKind.UrgentCallback, Facts(Summary(UrgencyLevel.Urgent), Lead(UrgencyLevel.Urgent)), new NotificationSettings()).Body;

        Assert.DoesNotContain("Open the call", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("electrical_arcing", "Electrical arcing")]
    [InlineData("water_electrical_contact", "Water near electrics")]
    [InlineData("new_rule_id", "New rule id")]
    [InlineData(null, "Safety hazard")]
    public void Hazards_read_as_words(string? ruleId, string expected) => Assert.Equal(expected, CallAlerts.Hazard(ruleId));

    // --- live-transfer design X3 ---

    [Theory]
    [InlineData(TransferStatus.Transferring, true)]
    [InlineData(TransferStatus.Failed, true)]
    [InlineData(TransferStatus.NotAnswered, true)]
    [InlineData(TransferStatus.Refused, false)]
    public void A_transfer_that_was_attempted_alerts_the_business_whatever_the_urgency(TransferStatus status, bool alerted)
    {
        var facts = Facts(Summary(UrgencyLevel.Routine)) with { Transfer = new CallTransfer(status, DateTimeOffset.UnixEpoch) };

        Assert.Equal(alerted ? [NotificationKind.TransferRequested] : [], CallAlerts.Expected(facts));
    }

    [Fact]
    public void Escalated_call_never_has_a_transfer_alert() =>
        Assert.Equal([NotificationKind.Safety], CallAlerts.Expected(
            Facts(Summary(UrgencyLevel.Urgent, "gas_odor")) with { Transfer = new CallTransfer(TransferStatus.Transferring, DateTimeOffset.UnixEpoch) }));

    [Fact]
    public void Transfer_message_names_the_number_and_asks_for_a_callback_if_unanswered()
    {
        var facts = Facts(Summary(UrgencyLevel.Routine), Lead(UrgencyLevel.Routine)) with
        {
            Profile = Profile with { TransferNumber = "+12175550199" },
            Transfer = new CallTransfer(TransferStatus.Transferring, DateTimeOffset.UnixEpoch),
        };

        var message = CallAlerts.Compose(NotificationKind.TransferRequested, facts, Settings);

        Assert.Equal("[TRANSFER] Caller asked for a person: Active water leak - Main Street Plumbing", message.Subject);
        Assert.Contains("being transferred to +12175550199", message.Body, StringComparison.Ordinal);
        Assert.Contains("If nobody answered, call the customer back.", message.Body, StringComparison.Ordinal);
        Assert.Contains("Callback number: +12175550123", message.Body, StringComparison.Ordinal);
    }
}
