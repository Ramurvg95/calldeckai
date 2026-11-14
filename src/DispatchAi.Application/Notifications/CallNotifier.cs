using DispatchAi.Application.Conversations;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Ordering;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Scheduling;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;

namespace DispatchAi.Application.Notifications;

/// <summary>
/// Reads a call's facts fresh from storage and sends the alerts they call for (design N3). Used by every trigger: the
/// safety escalation, an urgent lead or booking, a later tool call and the end-of-call report. Because each alert is
/// claimed once, calling it again is safe: it only sends what is missing or failed.
/// </summary>
public sealed class CallNotifier(
    NotificationService notifications,
    IConversationStore conversations,
    ILeadStore leads,
    IScheduleStore schedule,
    IntakeSessionService sessions,
    BusinessProfileService profiles,
    TradeConfigurationService tradeConfigurations,
    IOrderStore orders)
{
    /// <param name="callerNumber">The call's caller ID when the conversation does not have it yet.</param>
    /// <param name="businessNumber">The number the caller dialled, for the confirmation texts.</param>
    public async Task<IReadOnlyDictionary<NotificationKind, NotificationOutcome>> NotifyAsync(
        string conversationId, string? callerNumber, CancellationToken cancellationToken = default, string? businessNumber = null)
    {
        return await ReadAsync(conversationId, callerNumber, businessNumber, cancellationToken) is { } facts
            ? await notifications.NotifyAsync(facts, cancellationToken)
            : new Dictionary<NotificationKind, NotificationOutcome>();
    }

    /// <summary>
    /// Only one kind, if the call's facts expect it: for an event outside the call, such as the kitchen marking the order
    /// ready (kitchen-orders K4), which must not also send whatever else the call still owes.
    /// </summary>
    public async Task<NotificationOutcome?> NotifyOneAsync(string conversationId, NotificationKind kind, CancellationToken cancellationToken = default)
    {
        return await ReadAsync(conversationId, callerNumber: null, businessNumber: null, cancellationToken) is { } facts && CallAlerts.Expected(facts).Contains(kind)
            ? await notifications.NotifyAsync(kind, facts, cancellationToken)
            : null;
    }

    /// <summary>The cheap check for later tool calls: reads the call's facts only if one of its alerts needs a retry.</summary>
    public async Task RetryFailedAsync(string conversationId, string? callerNumber, CancellationToken cancellationToken = default, string? businessNumber = null)
    {
        if (await notifications.NeedsRetryAsync(conversationId, cancellationToken))
        {
            await NotifyAsync(conversationId, callerNumber, cancellationToken, businessNumber);
        }
    }

    private async Task<CallAlertFacts?> ReadAsync(string conversationId, string? callerNumber, string? businessNumber, CancellationToken cancellationToken)
    {
        if (await profiles.GetAsync(cancellationToken) is not { } profile)
        {
            return null; // not set up: no addresses to send to
        }

        var conversation = await conversations.GetAsync(conversationId, cancellationToken);
        var intake = await sessions.GetAsync(conversationId, cancellationToken);
        var definition = intake.Trade is { } trade
            ? await tradeConfigurations.GetEffectiveDefinitionAsync(trade, intake.DefinitionVersion, cancellationToken)
            : null;
        var lead = conversation?.LeadId is { } leadId ? await leads.GetAsync(leadId, cancellationToken) : null;
        var appointment = conversation?.AppointmentId is { } appointmentId ? await schedule.GetAppointmentAsync(appointmentId, cancellationToken) : null;
        var order = conversation?.OrderId is { } orderId ? await orders.GetAsync(orderId, cancellationToken) : null;

        return new CallAlertFacts(
            conversationId, profile, SummaryBuilder.Build(intake, definition), conversation?.CallerNumber ?? callerNumber, lead, appointment,
            conversation?.Transfer, businessNumber, order)
        {
            BookingTextConsent = conversation?.BookingTextConsent ?? false,
            CallbackTextConsent = conversation?.CallbackTextConsent ?? false,
        };
    }
}
