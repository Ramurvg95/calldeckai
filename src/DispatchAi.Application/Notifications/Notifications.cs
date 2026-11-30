namespace DispatchAi.Application.Notifications;

/// <summary>
/// What a call sends (design N3). Alerts to the business: <c>safety</c>, <c>urgent_booking</c>, <c>urgent_callback</c>,
/// <c>transfer_requested</c> (live-transfer design X3), <c>order_placed</c> (phone-ordering P6). Texts to the caller:
/// <c>booking_confirmation</c> and <c>callback_confirmation</c> (caller-confirmations), <c>order_confirmation</c>,
/// <c>order_ready</c> (kitchen-orders). A pickup changed on the call (pickup-change): <c>order_pickup_changed</c> to the
/// business, <c>order_pickup_changed_text</c> to the caller.
/// </summary>
public enum NotificationKind
{
    Safety,
    UrgentBooking,
    UrgentCallback,
    TransferRequested,
    BookingConfirmation,
    CallbackConfirmation,

    /// <summary>A placed phone order, emailed to the restaurant (phone-ordering design P6).</summary>
    OrderPlaced,

    /// <summary>The caller's order text, with consent.</summary>
    OrderConfirmation,

    /// <summary>The caller's "ready for pickup" text, with consent, when the kitchen marks the order ready (kitchen-orders K4).</summary>
    OrderReady,

    /// <summary>The caller changed the pickup time on the call: emailed to the restaurant (pickup-change).</summary>
    OrderPickupChanged,

    /// <summary>The caller's text with the new pickup time, with consent (pickup-change).</summary>
    OrderPickupChangedText,
}

public enum NotificationStatus
{
    /// <summary>Claimed and being sent; another attempt may take over once the lease has expired.</summary>
    Sending,
    Sent,

    /// <summary>The send failed; the call's later events retry it.</summary>
    Failed,

    /// <summary>Nothing to send, or nobody to send to (no address, no consent, opted out, no sender); final.</summary>
    Skipped,
}

/// <param name="Reason">A failure class or skip reason such as <c>unavailable</c> or <c>no_address</c>; never the message.</param>
public sealed record NotificationRecord(
    string ConversationId,
    NotificationKind Kind,
    NotificationStatus Status,
    int Attempts,
    int Recipients,
    DateTimeOffset? SentAtUtc,
    string? Reason);

/// <summary>The right to send one notification, held until <see cref="LeaseUntilUtc"/>.</summary>
public sealed record NotificationClaim(string ConversationId, NotificationKind Kind, string LeaseId, DateTimeOffset LeaseUntilUtc);

/// <summary>
/// One record per call and kind (design N2), claimed before sending so that every notification is sent at most once.
/// Scoped to the current tenant.
/// </summary>
public interface INotificationStore
{
    /// <summary>
    /// Creates the record as <see cref="NotificationStatus.Sending"/>, or takes over a failed one, one whose lease has
    /// expired, or one skipped for <see cref="NotificationService.NoConsent"/> (the caller may still agree later in the
    /// call, call-flow-fixes F1). Null when it was sent or otherwise skipped, or another attempt holds a live lease.
    /// </summary>
    Task<NotificationClaim?> ClaimAsync(string conversationId, NotificationKind kind, DateTimeOffset nowUtc, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>False when the claim was lost (its lease expired and another attempt took over).</summary>
    Task<bool> MarkSentAsync(NotificationClaim claim, DateTimeOffset sentAtUtc, int recipients, CancellationToken cancellationToken = default);

    Task<bool> MarkFailedAsync(NotificationClaim claim, string reason, CancellationToken cancellationToken = default);

    Task<bool> MarkSkippedAsync(NotificationClaim claim, string reason, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationRecord>> ListAsync(string conversationId, CancellationToken cancellationToken = default);
}
