namespace DispatchAi.Application.Messaging;

/// <summary>A text message to a caller (caller-confirmations spec). Body and number are caller details: never logged.</summary>
/// <param name="To">E.164.</param>
public sealed record TextMessage(string To, string Body);

/// <summary>Why a text was not sent, as a class only: the stored and logged reason never carries the message.</summary>
public enum TextFailure
{
    /// <summary>The service could not be reached, timed out or failed on its side; worth retrying.</summary>
    Unavailable,

    /// <summary>The service asked us to slow down; worth retrying.</summary>
    Throttled,

    /// <summary>The number cannot receive texts (invalid, a landline) or the request was refused; final.</summary>
    Rejected,

    /// <summary>The number has opted out of texts from our sender; final.</summary>
    OptedOut,
}

public sealed class TextSendException(TextFailure failure, Exception? innerException = null)
    : Exception($"Text not sent: {failure}.", innerException)
{
    public TextFailure Failure { get; } = failure;
}

/// <summary>
/// One way of sending texts (design T2): a local folder, Twilio or a fake. Implementations throw
/// <see cref="TextSendException"/>, never service types.
/// </summary>
public interface ITextSender
{
    string Name { get; }

    Task SendAsync(TextMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Numbers that opted out of texts (design T5), platform-wide. Checked before every text; a number is added when the
/// text service reports it opted out (or, once enabled, from a STOP reply).
/// </summary>
public interface IOptOutStore
{
    /// <param name="e164">The caller's number in E.164.</param>
    Task<bool> IsOptedOutAsync(string e164, CancellationToken cancellationToken = default);

    Task AddAsync(string e164, DateTimeOffset atUtc, CancellationToken cancellationToken = default);

    /// <summary>The number opted back in (START).</summary>
    Task RemoveAsync(string e164, CancellationToken cancellationToken = default);
}
