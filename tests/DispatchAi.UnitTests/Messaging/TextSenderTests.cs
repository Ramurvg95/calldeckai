using DispatchAi.Application.Messaging;
using DispatchAi.Infrastructure.Messaging;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Messaging;

/// <summary>Caller-confirmations task 1.1: the folder sender writes one readable file per text; the fake records.</summary>
public sealed class TextSenderTests : IDisposable
{
    private readonly string _outbox = Path.Combine(Path.GetTempPath(), "dispatch-sms-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FolderTextSender Folder() => new(Options.Create(new MessagingOptions { OutboxDirectory = _outbox }), TimeProvider.System);

    private static readonly TextMessage Message = new("+15555550123", "Main Street Home Services: your appointment is confirmed.");

    public void Dispose()
    {
        if (Directory.Exists(_outbox))
        {
            Directory.Delete(_outbox, recursive: true);
        }
    }

    [Fact]
    public async Task Folder_sender_writes_one_readable_file_per_text()
    {
        await Folder().SendAsync(Message, Ct);
        await Folder().SendAsync(Message with { To = "+15555550199" }, Ct);

        var files = Directory.GetFiles(_outbox);
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.EndsWith(".sms.txt", f, StringComparison.Ordinal));
        var texts = await Task.WhenAll(files.Select(f => File.ReadAllTextAsync(f, Ct)));
        Assert.Contains(texts, t => t.StartsWith("To: +15555550123\n", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.StartsWith("To: +15555550199\n", StringComparison.Ordinal));
        Assert.All(texts, t => Assert.EndsWith("\n\nMain Street Home Services: your appointment is confirmed.\n", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unwritable_folder_is_reported_as_unavailable()
    {
        await File.WriteAllTextAsync(_outbox, "a file where the folder should be", Ct);
        try
        {
            Assert.Equal(TextFailure.Unavailable, (await Assert.ThrowsAsync<TextSendException>(() => Folder().SendAsync(Message, Ct))).Failure);
        }
        finally
        {
            File.Delete(_outbox);
        }
    }

    [Fact]
    public async Task Fake_records_texts_and_can_fail_or_be_slow()
    {
        var fake = new FakeTextSender();
        await fake.SendAsync(Message, Ct);
        Assert.Single(fake.Sent);

        fake.Failing = TextFailure.OptedOut;
        Assert.Equal(TextFailure.OptedOut, (await Assert.ThrowsAsync<TextSendException>(() => fake.SendAsync(Message, Ct))).Failure);
        Assert.Equal((1, 2), (fake.Sent.Count, fake.Attempts));

        fake.Reset();
        fake.Delay = TimeSpan.FromSeconds(30);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fake.SendAsync(Message, cts.Token));
        Assert.Empty(fake.Sent);
    }
}
