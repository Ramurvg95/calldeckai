using DispatchAi.Application.Ordering;
using DispatchAi.Domain.Orders;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Notifications;

/// <summary>
/// The ready text through the call's notifications (kitchen-orders K4): the order is ready, so the call's facts now
/// expect <see cref="NotificationKind.OrderReady"/>, claimed once like every caller text. A failure is recorded by the
/// notification and retried at the call's next event; it never fails the status change.
/// </summary>
public sealed class NotifierOrderReadyText(CallNotifier notifier, ILogger<NotifierOrderReadyText> logger) : OrderReadyText
{
    public override async Task SendAsync(PlacedOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        try
        {
            // Only the ready text (never a late confirmation or email). No business number outside a call yet: the text
            // then has no "Questions? Call" line.
            await notifier.NotifyOneAsync(order.ConversationId, NotificationKind.OrderReady, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Ready text for order {Number} ({OrderId}) not completed ({ExceptionType}).", order.Number, order.OrderId, exception.GetType().Name);
        }
    }
}
