using DispatchAi.Application.Common;
using DispatchAi.Application.Messaging;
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
/// Sends a call's notifications at most once each (design N2) and records the outcome: alert emails to the business
/// and, with the caller's consent, confirmation texts to the caller (caller-confirmations). Retries are the same path:
/// a failed record is taken over, a missing one is created, a sent one is left alone.
/// </summary>
public sealed class NotificationService(
    INotificationStore store,
    NotificationSettings settings,
    ITenantContext tenant,
    TimeProvider time,
    ILogger<NotificationService> logger,
    IEmailSender? sender = null,
    ITextSender? texts = null,
    IOptOutStore? optOuts = null)
{
    public const string NoAddress = "no_address";
    public const string NoSender = "no_sender";
    public const string Timeout = "timeout";
    public const string NoConsent = "no_consent";
    public const string NoNumber = "no_number";
    public const string OptedOut = "opted_out";

    /// <summary>
    /// Every notification the call should have, sent or retried as needed (design N3). Kinds are independent records,
    /// so they are sent side by side: an email and a text together take as long as the slower one.
    /// </summary>
    public async Task<IReadOnlyDictionary<NotificationKind, NotificationOutcome>> NotifyAsync(CallAlertFacts facts, CancellationToken cancellationToken = default)
    {
        var kinds = CallAlerts.Expected(facts);
        var outcomes = await Task.WhenAll(kinds.Select(kind => NotifyAsync(kind, facts, cancellationToken)));
        return kinds.Zip(outcomes).ToDictionary(p => p.First, p => p.Second);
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

        var (skip, send, recipients) = CallAlerts.IsText(kind)
            ? await PlanTextAsync(kind, facts, cancellationToken)
            : PlanEmail(kind, facts);
        if (skip is not null)
        {
            await store.MarkSkippedAsync(claim, skip, cancellationToken);
            Log(kind, facts.ConversationId, NotificationOutcome.Skipped, skip);
            return NotificationOutcome.Skipped;
        }

        string? failure;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(settings.SendTimeout);
            await send!(timeout.Token);
            failure = null;
        }
        catch (EmailSendException ex)
        {
            failure = ex.Failure.ToString().ToLowerInvariant();
        }
        catch (TextSendException ex) when (ex.Failure == TextFailure.OptedOut)
        {
            // The text service knows the number opted out: remember it, and never try again (design T5).
            using var remember = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await optOuts!.AddAsync(CallAlerts.TextRecipient(kind, facts)!, time.GetUtcNow(), remember.Token);
            await store.MarkSkippedAsync(claim, OptedOut, remember.Token);
            Log(kind, facts.ConversationId, NotificationOutcome.Skipped, OptedOut);
            return NotificationOutcome.Skipped;
        }
        catch (TextSendException ex)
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
            await store.MarkSentAsync(claim, time.GetUtcNow(), recipients, record.Token);
            Log(kind, facts.ConversationId, NotificationOutcome.Sent, CallAlerts.IsText(kind) ? "1 number" : $"{recipients} address(es)");
            return NotificationOutcome.Sent;
        }

        await store.MarkFailedAsync(claim, failure, record.Token);
        Log(kind, facts.ConversationId, NotificationOutcome.Failed, failure);
        return NotificationOutcome.Failed;
    }

    private (string? Skip, Func<CancellationToken, Task>? Send, int Recipients) PlanEmail(NotificationKind kind, CallAlertFacts facts)
    {
        var addresses = facts.Profile.NotificationEmails;
        if (addresses.Count == 0 || sender is null)
        {
            return (addresses.Count == 0 ? NoAddress : NoSender, null, 0);
        }

        return (null, token => sender.SendAsync(CallAlerts.Compose(kind, facts, settings), token), addresses.Count);
    }

    /// <summary>In this order: consent, a number that can take texts, a configured sender, not opted out (design T3, T5).</summary>
    private async Task<(string? Skip, Func<CancellationToken, Task>? Send, int Recipients)> PlanTextAsync(
        NotificationKind kind, CallAlertFacts facts, CancellationToken cancellationToken)
    {
        if (!CallAlerts.HasTextConsent(kind, facts))
        {
            return (NoConsent, null, 0);
        }

        if (PhoneNumberNormalizer.ToE164(CallAlerts.TextRecipient(kind, facts)) is not { } number)
        {
            return (NoNumber, null, 0);
        }

        if (texts is null || optOuts is null)
        {
            return (NoSender, null, 0);
        }

        if (await optOuts.IsOptedOutAsync(number, cancellationToken))
        {
            return (OptedOut, null, 0);
        }

        var message = CallAlerts.ComposeText(kind, facts) with { To = number };
        return (null, token => texts.SendAsync(message, token), 1);
    }

    private void Log(NotificationKind kind, string conversationId, NotificationOutcome outcome, string detail) =>
        logger.LogInformation(
            "Notification {Kind} on call {CallId} for tenant {TenantId}: {Outcome} ({Detail}).", kind, conversationId, tenant.TenantId, outcome, detail);
}
