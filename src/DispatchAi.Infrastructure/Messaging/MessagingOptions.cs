namespace DispatchAi.Infrastructure.Messaging;

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    /// <summary><c>folder</c>, <c>twilio</c> or <c>fake</c>; unset means no text is sent (design T2).</summary>
    public string? Sender { get; set; }

    /// <summary>Where the folder sender writes; relative paths start at the working directory. Git-ignored.</summary>
    public string OutboxDirectory { get; set; } = "outbox";
}
