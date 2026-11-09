namespace DispatchAi.Infrastructure.Notifications;

public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary><c>folder</c>, <c>ses</c> or <c>fake</c>; unset means no email is sent (design N1).</summary>
    public string? Sender { get; set; }

    /// <summary>The verified sending address. The folder sender uses it only as the <c>From</c> header.</summary>
    public string FromAddress { get; set; } = "alerts@dispatch-ai.local";

    /// <summary>Where the folder sender writes; relative paths start at the working directory. Git-ignored.</summary>
    public string OutboxDirectory { get; set; } = "outbox";
}
