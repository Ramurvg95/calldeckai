using DispatchAi.Application.Leads;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Transfers;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Conversations;

/// <summary>One row of the conversation list (conversation-history spec). The caller number is masked.</summary>
/// <param name="CallerName">From the call's booking or callback request, if any.</param>
/// <param name="Problem">The intake category in words, for example "Active water leak".</param>
public sealed record ConversationListItem(
    string Id,
    DateTimeOffset StartedAtUtc,
    string CallerNumber,
    double? DurationSeconds,
    string? Trade,
    UrgencyLevel? Urgency,
    ConversationOutcome? Outcome,
    IReadOnlyList<string> SafetyFlags,
    string? CallerName = null,
    string? Problem = null);

/// <param name="ScanLimitReached">A search stopped at the scan limit: older calls were not searched (dashboard-redesign V4).</param>
public sealed record ConversationListPage(IReadOnlyList<ConversationListItem> Items, string? NextCursor, bool ScanLimitReached = false);

/// <summary>Search and filters for the call list (call-search spec). All parts are optional and combined.</summary>
/// <param name="Query">Matches the caller name, the problem or the trade; its digits, if any, the caller number.</param>
/// <param name="From">First local date included, in the business's time zone.</param>
/// <param name="To">Last local date included.</param>
public sealed record ConversationFilter(
    string? Query = null, ConversationOutcome? Outcome = null, UrgencyLevel? Urgency = null, bool SafetyOnly = false, DateOnly? From = null, DateOnly? To = null)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Query) && Outcome is null && Urgency is null && !SafetyOnly && From is null && To is null;
}

/// <summary>One period's headline figures (business-overview spec).</summary>
/// <param name="AverageReplyMs">Mean of the calls' average reply times, over calls with measured timing; null without any.</param>
public sealed record OverviewFigures(int Calls, int Booked, int Callbacks, int Safety, int Abandoned, int AfterHours, int? AverageReplyMs);

public sealed record DayCount(DateOnly Date, int Calls);

/// <param name="Reason"><c>safety_escalated</c>, <c>transfer_not_answered</c>, <c>alert_not_sent</c> or <c>callback_requested</c>.</param>
public sealed record FollowUpCall(string Id, DateTimeOffset StartedAtUtc, string Reason, string? CallerName, string CallerNumber, string? Problem);

/// <summary>The overview page (dashboard-redesign design V3): today and the last 7 days, in the business's time zone.</summary>
/// <param name="BusinessNumber">The number callers dial, for the empty state; null while not known to the tenant's data.</param>
public sealed record Overview(
    string? TimeZone,
    OverviewFigures Today,
    OverviewFigures Week,
    IReadOnlyList<DayCount> PerDay,
    IReadOnlyList<FollowUpCall> FollowUp,
    IReadOnlyList<ConversationListItem> Recent,
    string? BusinessNumber = null);

/// <summary>Dashboard settings (section <c>Dashboard</c>).</summary>
public sealed record DashboardSettings
{
    /// <summary>The most calls one filtered page request reads (design V4).</summary>
    public int SearchScanLimit { get; init; } = 1000;

    /// <summary>The most calls the overview reads for its week (design V3).</summary>
    public int OverviewScanLimit { get; init; } = 2000;
}

/// <param name="StartLocal">In the business's time zone, with its offset.</param>
/// <param name="Spoken">For example "Monday, November 30 at 2 PM".</param>
public sealed record LinkedAppointment(
    string Id, DateTimeOffset StartLocal, DateTimeOffset EndLocal, string Spoken, AppointmentStatus Status,
    string CustomerName, string CustomerPhone, string ServiceAddress);

public sealed record LinkedLead(
    string Id, string? Name, string? Phone, UrgencyLevel? Urgency, string? ServiceAddress, string? Description, IReadOnlyList<string> SafetyFlags);

/// <summary>A line of the call's order, as placed; <see cref="Allergy"/> when its note names one (phone-ordering P6).</summary>
public sealed record LinkedOrderLine(string ItemName, int Quantity, IReadOnlyList<string> Choices, string? Note, bool Allergy, long LineTotalCents);

/// <summary>The call's placed phone order (phone-ordering design P7).</summary>
/// <param name="PickupLocal">In the restaurant's time zone, with its offset.</param>
public sealed record LinkedOrder(
    string Id, string Number, string Status, DateTimeOffset PickupLocal, IReadOnlyList<LinkedOrderLine> Lines,
    long SubtotalCents, long TaxCents, long TotalCents, int TaxRateBasisPoints, string CustomerName, string CustomerPhone);

/// <summary>A business alert for the call (design N5): sent with the time, or not sent with the reason.</summary>
/// <param name="Reason">For a notification not sent: <c>no_address</c>, <c>no_sender</c>, or the failure class.</param>
public sealed record ConversationNotification(
    NotificationKind Kind, NotificationStatus Status, DateTimeOffset? SentAtUtc, int Recipients, string? Reason);

/// <summary>One conversation in full (conversation-history spec).</summary>
public sealed record ConversationDetail(
    string Id,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    double? DurationSeconds,
    string? EndedReason,
    string? CallerNumber,
    ConversationOutcome? Outcome,
    IReadOnlyList<string> SafetyFlags,
    bool TranscriptTruncated,
    IReadOnlyList<TranscriptTurn> Transcript,
    ServiceSummary? Summary,
    LinkedAppointment? Appointment,
    LinkedLead? Lead,
    IReadOnlyList<ConversationNotification> Notifications,
    CallTransfer? Transfer,
    CallLatency? Latency,
    LinkedOrder? Order = null);

/// <summary>Read-only views of the current tenant's conversations for the dashboard.</summary>
public sealed class ConversationQueries(
    IConversationStore conversations, IScheduleStore schedule, ILeadStore leads, IBusinessProfileStore profiles, INotificationStore notifications,
    DashboardSettings? settings = null, TimeProvider? time = null, Ordering.IOrderStore? orders = null)
{
    private readonly DashboardSettings _settings = settings ?? new DashboardSettings();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public const int MaxFollowUp = 10;
    public const int RecentCount = 5;

    /// <summary>
    /// The overview (business-overview spec): one key range on the call list for the local week (design V3), counted
    /// in memory; notification records are read only for calls that could have a failed alert.
    /// </summary>
    public async Task<Overview> OverviewAsync(CancellationToken cancellationToken = default)
    {
        var profile = await profiles.GetAsync(cancellationToken);
        var zone = profile is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), zone).DateTime);
        var weekStart = StartOfDay(today.AddDays(-6), zone);
        var todayStart = StartOfDay(today, zone);

        var week = new List<Conversation>();
        string? cursor = null;
        do
        {
            var page = await conversations.ListAsync(MaxPageSize, cursor, weekStart, null, cancellationToken);
            week.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null && week.Count < _settings.OverviewScanLimit);

        OverviewFigures Figures(IEnumerable<Conversation> calls)
        {
            var list = calls.ToList();
            var replies = list.Where(c => c.Latency?.TurnAverageMs is not null).Select(c => c.Latency!.TurnAverageMs!.Value).ToList();
            return new OverviewFigures(
                list.Count,
                list.Count(c => c.Outcome is ConversationOutcome.Booked or ConversationOutcome.OrderPlaced), // handled (phone-ordering P7)
                list.Count(c => c.Outcome == ConversationOutcome.LeadCaptured),
                list.Count(IsSafety),
                list.Count(c => c.Outcome == ConversationOutcome.Abandoned),
                profile is null ? 0 : list.Count(c => !TransferRules.IsWithin(profile.Hours, zone, c.StartedAtUtc)),
                replies.Count > 0 ? (int)Math.Round(replies.Average(), MidpointRounding.AwayFromZero) : null);
        }

        var perDay = Enumerable.Range(0, 7)
            .Select(i => today.AddDays(i - 6))
            .Select(day => new DayCount(day, week.Count(c => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(c.StartedAtUtc, zone).DateTime) == day)))
            .ToList();

        var followUp = new List<FollowUpCall>();
        foreach (var call in week)
        {
            if (followUp.Count == MaxFollowUp)
            {
                break;
            }

            if (await FollowUpReasonAsync(call, cancellationToken) is { } reason)
            {
                followUp.Add(new FollowUpCall(call.Id, call.StartedAtUtc, reason, call.CallerName, LogMask.Phone(call.CallerNumber), call.Summary?.CategoryLabel));
            }
        }

        var recent = await conversations.ListAsync(RecentCount, null, cancellationToken);
        return new Overview(
            profile?.TimeZone,
            Figures(week.Where(c => c.StartedAtUtc >= todayStart)),
            Figures(week),
            perDay,
            followUp,
            [.. recent.Items.Select(ToListItem)]);
    }

    private static bool IsSafety(Conversation c) =>
        c.Outcome == ConversationOutcome.SafetyEscalated || c.SafetyFlags.Contains(SummaryBuilder.LifeSafetyFlag);

    /// <summary>The first that applies, in the order of design V3; null for a call that needs nothing.</summary>
    private async Task<string?> FollowUpReasonAsync(Conversation call, CancellationToken cancellationToken)
    {
        if (IsSafety(call))
        {
            return "safety_escalated";
        }

        if (call.Transfer is { Status: TransferStatus.NotAnswered or TransferStatus.Failed })
        {
            return "transfer_not_answered";
        }

        // Only calls that could have a business alert are worth reading notification records for. A placed order's
        // kitchen email is one: if it failed, the kitchen may not know about the order (phone-ordering P6).
        if (call.Summary?.Urgency == UrgencyLevel.Urgent || call.Transfer is not null || call.OrderId is not null)
        {
            var records = await notifications.ListAsync(call.Id, cancellationToken);
            if (records.Any(n => !CallAlerts.IsText(n.Kind)
                && (n.Status == NotificationStatus.Failed || (n.Status == NotificationStatus.Skipped && n.Reason == NotificationService.NoAddress))))
            {
                return "alert_not_sent";
            }
        }

        return call.Outcome == ConversationOutcome.LeadCaptured ? "callback_requested" : null;
    }

    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <exception cref="ArgumentException">The cursor is not valid for this tenant's list.</exception>
    public async Task<ConversationListPage> ListAsync(int pageSize, string? cursor, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxPageSize);

        var page = await conversations.ListAsync(pageSize, cursor, cancellationToken);
        return new ConversationListPage([.. page.Items.Select(ToListItem)], page.NextCursor);
    }

    /// <summary>
    /// A filtered page (call-search spec): reads the list newest first, inside the date range when there is one, and
    /// keeps the matches, reading at most <see cref="DashboardSettings.SearchScanLimit"/> calls (design V4).
    /// </summary>
    /// <exception cref="ArgumentException">The cursor is not valid for this tenant's list.</exception>
    public async Task<ConversationListPage> SearchAsync(ConversationFilter filter, int pageSize, string? cursor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxPageSize);
        if (filter.IsEmpty)
        {
            return await ListAsync(pageSize, cursor, cancellationToken);
        }

        var zone = await ZoneAsync(cancellationToken);
        DateTimeOffset? fromUtc = filter.From is { } from ? StartOfDay(from, zone) : null;
        DateTimeOffset? toUtc = filter.To is { } to ? StartOfDay(to.AddDays(1), zone) : null;
        var digits = new string((filter.Query ?? "").Where(char.IsAsciiDigit).ToArray());
        var text = new string((filter.Query ?? "").Where(c => !char.IsAsciiDigit(c)).ToArray()).Trim();

        var matches = new List<ConversationListItem>();
        var scanned = 0;
        var next = cursor;
        while (true)
        {
            var batch = Math.Min(MaxPageSize, _settings.SearchScanLimit - scanned);
            var page = await conversations.ListAsync(batch, next, fromUtc, toUtc, cancellationToken);
            foreach (var conversation in page.Items)
            {
                scanned++;
                if (!Matches(conversation, filter, text, digits))
                {
                    continue;
                }

                matches.Add(ToListItem(conversation));
                if (matches.Count == pageSize)
                {
                    // Full: continue right after this call, even mid-batch, so nothing is skipped.
                    var more = page.NextCursor is not null || !ReferenceEquals(conversation, page.Items[^1]);
                    return new ConversationListPage(matches, more ? conversations.CursorAfter(conversation) : null);
                }
            }

            next = page.NextCursor;
            if (next is null)
            {
                return new ConversationListPage(matches, null);
            }

            if (scanned >= _settings.SearchScanLimit)
            {
                return new ConversationListPage(matches, next, ScanLimitReached: true);
            }
        }
    }

    private static bool Matches(Conversation c, ConversationFilter filter, string text, string digits)
    {
        if ((filter.Outcome is { } outcome && c.Outcome != outcome)
            || (filter.Urgency is { } urgency && c.Summary?.Urgency != urgency)
            || (filter.SafetyOnly && c.Outcome != ConversationOutcome.SafetyEscalated && c.SafetyFlags.Count == 0))
        {
            return false;
        }

        // The full number is compared here; the result shows it masked.
        if (digits.Length > 0 && !new string((c.CallerNumber ?? "").Where(char.IsAsciiDigit).ToArray()).Contains(digits, StringComparison.Ordinal))
        {
            return false;
        }

        return text.Length == 0
            || new[] { c.CallerName, c.Summary?.CategoryLabel, c.Summary?.Trade }
                .Any(field => field?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
    }

    private static ConversationListItem ToListItem(Conversation c) =>
        new(c.Id, c.StartedAtUtc, LogMask.Phone(c.CallerNumber), c.DurationSeconds, c.Summary?.Trade, c.Summary?.Urgency, c.Outcome, c.SafetyFlags,
            c.CallerName, c.Summary?.CategoryLabel);

    private static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone) => SlotCalculator.ToUtc(date, TimeOnly.MinValue, zone);

    /// <returns>Null if the current tenant has no such conversation (including when another tenant has it).</returns>
    public async Task<ConversationDetail?> GetAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        if (await conversations.GetAsync(conversationId, cancellationToken) is not { } conversation)
        {
            return null;
        }

        var transcript = await conversations.GetTranscriptAsync(conversationId, cancellationToken);

        LinkedAppointment? appointment = null;
        if (conversation.AppointmentId is { } appointmentId && await schedule.GetAppointmentAsync(appointmentId, cancellationToken) is { } booked)
        {
            var zone = await ZoneAsync(cancellationToken);
            var start = TimeZoneInfo.ConvertTime(booked.StartUtc, zone);
            appointment = new LinkedAppointment(booked.Id, start, TimeZoneInfo.ConvertTime(booked.EndUtc, zone), SlotCalculator.Spoken(start),
                booked.Status, booked.CustomerName, booked.CustomerPhone, booked.ServiceAddress);
        }

        LinkedLead? lead = null;
        if (conversation.LeadId is { } leadId && await leads.GetAsync(leadId, cancellationToken) is { } stored)
        {
            lead = new LinkedLead(stored.Id, stored.Name, stored.Phone, stored.Urgency, stored.ServiceAddress, stored.Description, stored.SafetyFlags);
        }

        LinkedOrder? order = null;
        if (conversation.OrderId is { } orderId && orders is not null && await orders.GetAsync(orderId, cancellationToken) is { } placed)
        {
            order = new LinkedOrder(placed.OrderId, placed.Number, placed.Status, placed.PickupLocal,
                [.. placed.Lines.Select(l => new LinkedOrderLine(l.ItemName, l.Quantity, [.. l.Choices.Select(c => c.OptionName)], l.Note, CallAlerts.NamesAllergy(l.Note), l.LineTotalCents))],
                placed.Totals.SubtotalCents, placed.Totals.TaxCents, placed.Totals.TotalCents, placed.Totals.TaxRateBasisPoints, placed.CustomerName, placed.CustomerPhone);
        }

        var alerts = await notifications.ListAsync(conversationId, cancellationToken);

        return new ConversationDetail(
            conversation.Id, conversation.StartedAtUtc, conversation.EndedAtUtc, conversation.DurationSeconds, conversation.EndedReason,
            conversation.CallerNumber, conversation.Outcome, conversation.SafetyFlags, conversation.TranscriptTruncated,
            transcript, conversation.Summary, appointment, lead,
            [.. alerts.Select(n => new ConversationNotification(n.Kind, n.Status, n.SentAtUtc, n.Recipients, n.Reason))],
            conversation.Transfer,
            conversation.Latency,
            order);
    }

    private async Task<TimeZoneInfo> ZoneAsync(CancellationToken cancellationToken) =>
        await profiles.GetAsync(cancellationToken) is { } profile
            ? TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone)
            : TimeZoneInfo.Utc;
}
