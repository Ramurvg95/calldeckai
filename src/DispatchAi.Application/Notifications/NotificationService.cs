using DispatchAi.Application.Tenancy;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Notifications;

public enum NotificationOutcome
{
    Sent,
    Failed,
    Skipped,

    /// <summary>Already sent or skipped, or another attempt is sending it now: nothing was done.</summary>
    AlreadyHandled,
}

/// <summary>
/// Sends a call's business alerts at most once each (design N2) and records the outcome. Retries are the same path:
/// a failed record is taken over, a missing one is created, a sent one is left alone.
/// </summary>
public sealed class NotificationService(
    INotificationStore store,
    NotificationSettings settings,
    ITenantContext tenant,
    TimeProvider time,
    ILogger<NotificationService> logger,
    IEmailSender? sender = null)
{
    public const string NoAddress = "no_address";
    public const string NoSender = "no_sender";
    public const string Timeout = "timeout";

    /// <summary>Every alert the call should have, sent or retried as needed (design N3).</summary>
    public async Task<IReadOnlyDictionary<NotificationKind, NotificationOutcome>> NotifyAsync(CallAlertFacts facts, CancellationToken cancellationToken = default)
    {
        var outcomes = new Dictionary<NotificationKind, NotificationOutcome>();
        foreach (var kind in CallAlerts.Expected(facts))
        {
            outcomes[kind] = await NotifyAsync(kind, facts, cancellationToken);
        }

        return outcomes;
    }

    /// <summary>True when one of the call's notifications failed or was left mid-send, so a retry is worth its reads.</summary>
    public async Task<bool> NeedsRetryAsync(string conversationId, CancellationToken cancellationToken = default) =>
        (await store.ListAsync(conversationId, cancellationToken)).Any(n => n.Status is NotificationStatus.Failed or NotificationStatus.Sending);

    public async Task<NotificationOutcome> NotifyAsync(NotificationKind kind, CallAlertFacts facts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (await store.ClaimAsync(facts.ConversationId, kind, time.GetUtcNow(), settings.Lease, cancellationToken) is not { } claim)
        {
            return NotificationOutcome.AlreadyHandled;
        }

        var recipients = facts.Profile.NotificationEmails;
        if (recipients.Count == 0 || sender is null)
        {
            var reason = recipients.Count == 0 ? NoAddress : NoSender;
            await store.MarkSkippedAsync(claim, reason, cancellationToken);
            Log(kind, facts.ConversationId, NotificationOutcome.Skipped, reason);
            return NotificationOutcome.Skipped;
        }

        string? failure;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(settings.SendTimeout);
            await sender.SendAsync(CallAlerts.Compose(kind, facts, settings), timeout.Token);
            failure = null;
        }
        catch (EmailSendException ex)
        {
            failure = ex.Failure.ToString().ToLowerInvariant();
        }
        catch (OperationCanceledException)
        {
            failure = Timeout; // the send's own timeout, or the tool's budget ending first
        }

        // Recorded even when the tool's budget has ended, so the outcome is never lost to the caller's deadline.
        using var record = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        if (failure is null)
        {
            await store.MarkSentAsync(claim, time.GetUtcNow(), recipients.Count, record.Token);
            Log(kind, facts.ConversationId, NotificationOutcome.Sent, $"{recipients.Count} address(es)");
            return NotificationOutcome.Sent;
        }

        await store.MarkFailedAsync(claim, failure, record.Token);
        Log(kind, facts.ConversationId, NotificationOutcome.Failed, failure);
        return NotificationOutcome.Failed;
    }

    private void Log(NotificationKind kind, string conversationId, NotificationOutcome outcome, string detail) =>
        logger.LogInformation(
            "Notification {Kind} on call {CallId} for tenant {TenantId}: {Outcome} ({Detail}).", kind, conversationId, tenant.TenantId, outcome, detail);
}
