using System.Collections.Concurrent;
using DispatchAi.Application.Notifications;

namespace DispatchAi.Infrastructure.Notifications;

/// <summary>Records messages for tests (design N1); switches simulate a slow or failing email service.</summary>
public sealed class FakeEmailSender : IEmailSender
{
    public const string SenderName = "fake";

    private readonly ConcurrentQueue<EmailMessage> _sent = new();
    private int _attempts;

    public string Name => SenderName;

    /// <summary>Messages accepted so far, in order.</summary>
    public IReadOnlyList<EmailMessage> Sent => [.. _sent];

    /// <summary>Sends tried so far, including failed ones.</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>Added before every answer; honours cancellation, as a real HTTP call would.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>When set, every send throws <see cref="EmailSendException"/> with this failure.</summary>
    public EmailFailure? Failing { get; set; }

    /// <summary>Back to a healthy sender with no messages.</summary>
    public void Reset()
    {
        _sent.Clear();
        Volatile.Write(ref _attempts, 0);
        Delay = TimeSpan.Zero;
        Failing = null;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _attempts);
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (Failing is { } failure)
        {
            throw new EmailSendException(failure);
        }

        _sent.Enqueue(message);
    }
}
