using System.Collections.Concurrent;
using DispatchAi.Application.Messaging;

namespace DispatchAi.Infrastructure.Messaging;

/// <summary>Records texts for tests (design T2); switches simulate a slow or failing text service.</summary>
public sealed class FakeTextSender : ITextSender
{
    public const string SenderName = "fake";

    private readonly ConcurrentQueue<TextMessage> _sent = new();
    private int _attempts;

    public string Name => SenderName;

    public IReadOnlyList<TextMessage> Sent => [.. _sent];

    /// <summary>Sends tried so far, including failed ones.</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>Added before every answer; honours cancellation, as a real HTTP call would.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>When set, every send throws <see cref="TextSendException"/> with this failure.</summary>
    public TextFailure? Failing { get; set; }

    public void Reset()
    {
        _sent.Clear();
        Volatile.Write(ref _attempts, 0);
        Delay = TimeSpan.Zero;
        Failing = null;
    }

    public async Task SendAsync(TextMessage message, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _attempts);
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (Failing is { } failure)
        {
            throw new TextSendException(failure);
        }

        _sent.Enqueue(message);
    }
}
