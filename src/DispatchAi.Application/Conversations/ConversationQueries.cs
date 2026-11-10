using DispatchAi.Application.Leads;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Scheduling;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Application.Conversations;

/// <summary>One row of the conversation list (conversation-history spec). The caller number is masked.</summary>
public sealed record ConversationListItem(
    string Id,
    DateTimeOffset StartedAtUtc,
    string CallerNumber,
    double? DurationSeconds,
    string? Trade,
    UrgencyLevel? Urgency,
    ConversationOutcome? Outcome,
    IReadOnlyList<string> SafetyFlags);

public sealed record ConversationListPage(IReadOnlyList<ConversationListItem> Items, string? NextCursor);

/// <param name="StartLocal">In the business's time zone, with its offset.</param>
/// <param name="Spoken">For example "Monday, November 30 at 2 PM".</param>
public sealed record LinkedAppointment(
    string Id, DateTimeOffset StartLocal, DateTimeOffset EndLocal, string Spoken, AppointmentStatus Status,
    string CustomerName, string CustomerPhone, string ServiceAddress);

public sealed record LinkedLead(
    string Id, string? Name, string? Phone, UrgencyLevel? Urgency, string? ServiceAddress, string? Description, IReadOnlyList<string> SafetyFlags);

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
    CallLatency? Latency);

/// <summary>Read-only views of the current tenant's conversations for the dashboard.</summary>
public sealed class ConversationQueries(
    IConversationStore conversations, IScheduleStore schedule, ILeadStore leads, IBusinessProfileStore profiles, INotificationStore notifications)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <exception cref="ArgumentException">The cursor is not valid for this tenant's list.</exception>
    public async Task<ConversationListPage> ListAsync(int pageSize, string? cursor, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxPageSize);

        var page = await conversations.ListAsync(pageSize, cursor, cancellationToken);
        return new ConversationListPage(
            [.. page.Items.Select(c => new ConversationListItem(
                c.Id, c.StartedAtUtc, LogMask.Phone(c.CallerNumber), c.DurationSeconds,
                c.Summary?.Trade, c.Summary?.Urgency, c.Outcome, c.SafetyFlags))],
            page.NextCursor);
    }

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

        var alerts = await notifications.ListAsync(conversationId, cancellationToken);

        return new ConversationDetail(
            conversation.Id, conversation.StartedAtUtc, conversation.EndedAtUtc, conversation.DurationSeconds, conversation.EndedReason,
            conversation.CallerNumber, conversation.Outcome, conversation.SafetyFlags, conversation.TranscriptTruncated,
            transcript, conversation.Summary, appointment, lead,
            [.. alerts.Select(n => new ConversationNotification(n.Kind, n.Status, n.SentAtUtc, n.Recipients, n.Reason))],
            conversation.Transfer,
            conversation.Latency);
    }

    private async Task<TimeZoneInfo> ZoneAsync(CancellationToken cancellationToken) =>
        await profiles.GetAsync(cancellationToken) is { } profile
            ? TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZone)
            : TimeZoneInfo.Utc;
}
