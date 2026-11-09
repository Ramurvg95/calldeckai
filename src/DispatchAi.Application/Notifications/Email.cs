namespace DispatchAi.Application.Notifications;

/// <summary>
/// A plain-text email to a business (business-notifications spec). Its subject and body hold caller details: never
/// logged.
/// </summary>
public sealed record EmailMessage(IReadOnlyList<string> To, string Subject, string Body);

/// <summary>Why a send failed, as a class only: the stored and logged reason never carries the message.</summary>
public enum EmailFailure
{
    /// <summary>The service could not be reached, timed out or failed on its side; worth retrying.</summary>
    Unavailable,

    /// <summary>The service asked us to slow down; worth retrying.</summary>
    Throttled,

    /// <summary>The service refused the message (for example an unverified address); retrying will not help.</summary>
    Rejected,
}

public sealed class EmailSendException(EmailFailure failure, Exception? innerException = null)
    : Exception($"Email not sent: {failure}.", innerException)
{
    public EmailFailure Failure { get; } = failure;
}

/// <summary>
/// One way of sending email (design N1): a local folder, Amazon SES or a fake. Implementations throw
/// <see cref="EmailSendException"/>, never service types.
/// </summary>
public interface IEmailSender
{
    string Name { get; }

    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}
