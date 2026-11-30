using System.Globalization;
using System.Text;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Messaging;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Ordering;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Orders;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Notifications;

/// <summary>What is known about a call when its alerts are decided: read fresh from storage by the caller.</summary>
/// <param name="Summary">The intake's service summary (urgency, category, technician summary, escalation rule).</param>
/// <param name="CallerNumber">The caller ID from the call metadata, used when there is no lead.</param>
/// <param name="Lead">The call's linked lead, if any (for an escalated call, its life-safety lead).</param>
/// <param name="Appointment">The call's confirmed booking, if any.</param>
/// <param name="Transfer">The call's request to speak to a person, if any.</param>
/// <param name="BusinessNumber">The number the caller dialled (E.164), for the confirmation texts.</param>
/// <param name="Order">The call's placed phone order, if any (phone-ordering design P6).</param>
public sealed record CallAlertFacts(
    string ConversationId,
    BusinessProfile Profile,
    ServiceSummary Summary,
    string? CallerNumber,
    Lead? Lead,
    Appointment? Appointment,
    CallTransfer? Transfer = null,
    string? BusinessNumber = null,
    PlacedOrder? Order = null)
{
    public bool BookingTextConsent { get; init; }

    public bool CallbackTextConsent { get; init; }
}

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
    /// have one. <c>soon</c> and <c>routine</c> are never emailed. A placed order always has its email and its text
    /// record: the kitchen must hear of it whatever else happened on the call.
    /// </summary>
    public static IReadOnlyList<NotificationKind> Expected(CallAlertFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        IReadOnlyList<NotificationKind> order = facts.Order switch
        {
            null => [],
            // Once the kitchen marks it ready (or later picked up), the caller's ready text too (kitchen-orders K4).
            { Status: OrderStatuses.Ready or OrderStatuses.PickedUp } => [NotificationKind.OrderPlaced, NotificationKind.OrderConfirmation, NotificationKind.OrderReady],
            _ => [NotificationKind.OrderPlaced, NotificationKind.OrderConfirmation],
        };
        if (facts.Order is { PickupChangedAtUtc: not null })
        {
            // pickup-change: the kitchen must hear of the new time; the caller's text says it too, with consent.
            order = [.. order, NotificationKind.OrderPickupChanged, NotificationKind.OrderPickupChangedText];
        }
        if (facts.Summary.EscalatedRuleId is not null)
        {
            return [NotificationKind.Safety, .. order];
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

        // Whatever its urgency: the caller expects a person, and the transfer may not be answered (design X3).
        if (facts.Transfer is { Status: not TransferStatus.Refused })
        {
            kinds.Add(NotificationKind.TransferRequested);
        }

        // Caller texts (caller-confirmations): one record per booking or callback request, whether or not the caller
        // agreed, so the call shows "not sent: no consent" rather than nothing.
        if (facts.Appointment is not null)
        {
            kinds.Add(NotificationKind.BookingConfirmation);
        }

        if (facts.Lead is not null)
        {
            kinds.Add(NotificationKind.CallbackConfirmation);
        }

        kinds.AddRange(order);
        return kinds;
    }

    /// <summary>The message to the tenant's addresses. It holds caller details by design: never log it.</summary>
    public static EmailMessage Compose(NotificationKind kind, CallAlertFacts facts, NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(settings);
        if (kind == NotificationKind.OrderPlaced)
        {
            return ComposeOrder(facts, settings);
        }

        if (kind == NotificationKind.OrderPickupChanged)
        {
            return ComposePickupChanged(facts, settings);
        }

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

            case NotificationKind.TransferRequested:
                subject = $"[TRANSFER] Caller asked for a person: {problem} - {business}";
                body.AppendLine(CultureInfo.InvariantCulture, $"A caller asked to speak to a person and is being transferred to {facts.Profile.TransferNumber ?? "your transfer number"}.");
                body.AppendLine("If nobody answered, call the customer back.");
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

        CallLink(body, facts, settings);
        return new EmailMessage(facts.Profile.NotificationEmails, subject, body.ToString());
    }

    /// <summary>
    /// The kitchen's copy of a placed order (design P6): allergy notes first, then every line with its choices and note,
    /// the totals, and the customer's name and callback number, so staff can call back about anything unclear.
    /// </summary>
    private static EmailMessage ComposeOrder(CallAlertFacts facts, NotificationSettings settings)
    {
        var order = facts.Order ?? throw new ArgumentException("An order alert needs the order.", nameof(facts));
        var pickup = order.PickupLocal.ToString("h:mm tt", CultureInfo.InvariantCulture);
        var total = OrderPricing.Money(order.Totals.TotalCents);
        var subject = $"New phone order {order.Number} — pickup {pickup} — {total}";
        var body = new StringBuilder();

        var allergies = order.Lines.Where(l => NamesAllergy(l.Note)).ToList();
        foreach (var line in allergies)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"ALLERGY: {line.ItemName}: \"{line.Note}\"");
        }

        if (allergies.Count > 0)
        {
            body.AppendLine("The assistant did not say any dish is safe. Check with the customer before cooking.");
            body.AppendLine();
        }

        body.AppendLine(CultureInfo.InvariantCulture, $"Order {order.Number}, pickup at {pickup} ({order.PickupLocal.ToString("ddd MMM d", CultureInfo.InvariantCulture)}). Payment at pickup.");
        body.AppendLine();
        foreach (var line in order.Lines)
        {
            var choices = line.Choices.Count == 0 ? "" : $" ({string.Join(", ", line.Choices.Select(c => c.OptionName))})";
            body.AppendLine(CultureInfo.InvariantCulture, $"{line.Quantity} x {line.ItemName}{choices}  {OrderPricing.Money(line.LineTotalCents)}");
            if (line.Note is { Length: > 0 } note)
            {
                body.AppendLine(CultureInfo.InvariantCulture, $"    Note: {note}");
            }
        }

        body.AppendLine();
        body.AppendLine(CultureInfo.InvariantCulture, $"Subtotal: {OrderPricing.Money(order.Totals.SubtotalCents)}");
        body.AppendLine(CultureInfo.InvariantCulture, $"Tax ({OrderPricing.Rate(order.Totals.TaxRateBasisPoints)}): {OrderPricing.Money(order.Totals.TaxCents)}");
        body.AppendLine(CultureInfo.InvariantCulture, $"Total: {total}");
        body.AppendLine();
        body.AppendLine(CultureInfo.InvariantCulture, $"Name: {order.CustomerName}");
        body.AppendLine(CultureInfo.InvariantCulture, $"Callback number: {order.CustomerPhone}");
        CallLink(body, facts, settings);
        return new EmailMessage(facts.Profile.NotificationEmails, subject, body.ToString());
    }

    /// <summary>pickup-change: the kitchen's notice of a new pickup time, with the old one, so nobody cooks for the wrong time.</summary>
    private static EmailMessage ComposePickupChanged(CallAlertFacts facts, NotificationSettings settings)
    {
        var order = facts.Order ?? throw new ArgumentException("A pickup change needs the order.", nameof(facts));
        var now = order.PickupLocal.ToString("h:mm tt", CultureInfo.InvariantCulture);
        var was = order.PickupChangedFrom?.ToString("h:mm tt", CultureInfo.InvariantCulture) ?? "the earlier time";
        var body = new StringBuilder();
        body.AppendLine(CultureInfo.InvariantCulture, $"The caller changed the pickup time of order {order.Number} on the call.");
        body.AppendLine();
        body.AppendLine(CultureInfo.InvariantCulture, $"New pickup: {now} ({order.PickupLocal.ToString("ddd MMM d", CultureInfo.InvariantCulture)})");
        body.AppendLine(CultureInfo.InvariantCulture, $"Was: {was}");
        body.AppendLine();
        foreach (var line in order.Lines)
        {
            var choices = line.Choices.Count == 0 ? "" : $" ({string.Join(", ", line.Choices.Select(c => c.OptionName))})";
            body.AppendLine(CultureInfo.InvariantCulture, $"{line.Quantity} x {line.ItemName}{choices}");
        }

        body.AppendLine();
        body.AppendLine(CultureInfo.InvariantCulture, $"Name: {order.CustomerName}");
        body.AppendLine(CultureInfo.InvariantCulture, $"Callback number: {order.CustomerPhone}");
        CallLink(body, facts, settings);
        return new EmailMessage(facts.Profile.NotificationEmails, $"Pickup time changed: order {order.Number} now {now} (was {was})", body.ToString());
    }

    private static readonly HashSet<string> AllergyWords = new(StringComparer.Ordinal)
    {
        "peanut", "nut", "gluten", "dairy", "egg", "shellfish", "sesame", "soy",
    };

    /// <summary>True when a note names an allergy (design P6): a word starting "allerg", or a common allergen.</summary>
    public static bool NamesAllergy(string? note) =>
        MenuMatcher.Words(note).Any(w => w.StartsWith("allerg", StringComparison.Ordinal) || AllergyWords.Contains(w));

    private static void CallLink(StringBuilder body, CallAlertFacts facts, NotificationSettings settings)
    {
        if (settings.DashboardBaseUrl is { Length: > 0 } dashboard)
        {
            body.AppendLine();
            body.AppendLine(CultureInfo.InvariantCulture, $"Open the call: {dashboard.TrimEnd('/')}/conversations/{Uri.EscapeDataString(facts.ConversationId)}");
        }
    }

    public static bool IsText(NotificationKind kind) =>
        kind is NotificationKind.BookingConfirmation or NotificationKind.CallbackConfirmation or NotificationKind.OrderConfirmation or NotificationKind.OrderReady
            or NotificationKind.OrderPickupChangedText;

    public static bool HasTextConsent(NotificationKind kind, CallAlertFacts facts) => kind switch
    {
        NotificationKind.BookingConfirmation => facts.BookingTextConsent,
        NotificationKind.CallbackConfirmation => facts.CallbackTextConsent,
        NotificationKind.OrderConfirmation or NotificationKind.OrderReady or NotificationKind.OrderPickupChangedText => facts.Order?.TextConsent ?? false,
        _ => false,
    };

    /// <summary>The callback number the caller confirmed: the booking's, the lead's or the order's.</summary>
    public static string? TextRecipient(NotificationKind kind, CallAlertFacts facts) => kind switch
    {
        NotificationKind.BookingConfirmation => facts.Appointment?.CustomerPhone,
        NotificationKind.CallbackConfirmation => facts.Lead?.Phone,
        NotificationKind.OrderConfirmation or NotificationKind.OrderReady or NotificationKind.OrderPickupChangedText => facts.Order?.CustomerPhone,
        _ => null,
    };

    /// <summary>The caller's text (design T4); <see cref="TextMessage.To"/> is the unchecked callback number.</summary>
    public static TextMessage ComposeText(NotificationKind kind, CallAlertFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var business = facts.Profile.BusinessName;
        return kind switch
        {
            NotificationKind.BookingConfirmation when facts.Appointment is { } appointment => new TextMessage(
                appointment.CustomerPhone,
                ConfirmationTexts.Booking(
                    business,
                    TimeZoneInfo.ConvertTime(appointment.StartUtc, TimeZoneInfo.FindSystemTimeZoneById(facts.Profile.TimeZone)),
                    appointment.ServiceAddress,
                    facts.BusinessNumber)),
            NotificationKind.CallbackConfirmation => new TextMessage(facts.Lead?.Phone ?? "", ConfirmationTexts.Callback(business, facts.BusinessNumber)),
            NotificationKind.OrderConfirmation when facts.Order is { } order => new TextMessage(
                order.CustomerPhone, ConfirmationTexts.Order(business, order.Number, order.Totals.TotalCents, order.PickupLocal, facts.BusinessNumber)),
            NotificationKind.OrderReady when facts.Order is { } ready => new TextMessage(
                ready.CustomerPhone, ConfirmationTexts.OrderReady(business, ready.Number, facts.BusinessNumber)),
            NotificationKind.OrderPickupChangedText when facts.Order is { } moved => new TextMessage(
                moved.CustomerPhone, ConfirmationTexts.PickupChanged(business, moved.Number, moved.PickupLocal, facts.BusinessNumber)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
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
