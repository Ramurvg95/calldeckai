using DispatchAi.Application.Notifications;

namespace DispatchAi.Api.Webhooks.Tools;

/// <summary>
/// Runs the call's business alerts from a webhook (design N3) without ever changing what the webhook answers: every
/// failure is logged by type and swallowed, and each pass has its own time slice. Scoped to one webhook message, so the
/// dispatcher's retry is skipped when a tool of the same message already ran a pass.
/// </summary>
public sealed class CallAlertTrigger(CallNotifier notifier, NotificationSettings settings, VapiTenantResolver line, ILogger<CallAlertTrigger> logger)
{
    /// <summary>True once this message has run an alert pass.</summary>
    public bool Attempted { get; private set; }

    /// <summary>Sends whatever the call's facts call for: after an escalation, an urgent lead or booking, or the call's end.</summary>
    public Task NotifyAsync(string conversationId, string? callerNumber, CancellationToken cancellationToken) =>
        RunAsync(conversationId, slice => notifier.NotifyAsync(conversationId, callerNumber, slice, line.DialledNumber), cancellationToken);

    /// <summary>At a later tool call: retries the call's failed alerts, unless this message already ran a pass.</summary>
    public Task RetryAsync(string conversationId, string? callerNumber, CancellationToken cancellationToken) =>
        Attempted ? Task.CompletedTask : RunAsync(conversationId, slice => notifier.RetryFailedAsync(conversationId, callerNumber, slice, line.DialledNumber), cancellationToken);

    private async Task RunAsync(string conversationId, Func<CancellationToken, Task> pass, CancellationToken cancellationToken)
    {
        Attempted = true;
        using var slice = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        slice.CancelAfter(settings.SendTimeout + TimeSpan.FromMilliseconds(500)); // storage reads and writes around the send
        try
        {
            await pass(slice.Token);
        }
        catch (Exception exception)
        {
            // The alert stays failed or missing and is retried at the call's next event; the caller is not affected.
            logger.LogWarning("Business alerts for call {ConversationId} not completed ({ExceptionType}).", conversationId, exception.GetType().Name);
        }
    }
}
