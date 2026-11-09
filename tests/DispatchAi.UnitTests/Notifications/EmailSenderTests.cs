using System.Text;
using DispatchAi.Application.Notifications;
using DispatchAi.Infrastructure.Notifications;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Notifications;

/// <summary>Notifications task 1.2: the folder sender writes one readable <c>.eml</c> per message; the fake records.</summary>
public sealed class EmailSenderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 4, 5, TimeSpan.Zero);

    private readonly string _outbox = Path.Combine(Path.GetTempPath(), "dispatch-outbox-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private FolderEmailSender Folder() => new(
        Options.Create(new NotificationOptions { OutboxDirectory = _outbox, FromAddress = "alerts@example.com" }),
        new FixedTime(Now));

    private static EmailMessage Message(string subject = "[SAFETY] Gas odour: call back now - Demo Plumbing") =>
        new(["owner@example.com", "office@example.com"], subject, "A caller reported a gas smell.\nCall back: +12175550123\n");

    public void Dispose()
    {
        if (Directory.Exists(_outbox))
        {
            Directory.Delete(_outbox, recursive: true);
        }
    }

    private static (Dictionary<string, string> Headers, string Body) Parse(string eml)
    {
        var split = eml.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.True(split > 0, "headers and body are separated by a blank line");
        var headers = eml[..split].Split("\r\n").Select(l => l.Split(": ", 2)).ToDictionary(p => p[0], p => p[1]);
        return (headers, eml[(split + 4)..]);
    }

    [Fact]
    public async Task Folder_sender_writes_one_eml_per_message_with_subject_and_body()
    {
        var sender = Folder();

        await sender.SendAsync(Message(), Ct);
        await sender.SendAsync(Message("[URGENT] Callback request: Active water leak - Demo Plumbing"), Ct);

        var files = Directory.GetFiles(_outbox).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.EndsWith(".eml", f, StringComparison.Ordinal));
        var subjects = new List<string>();
        foreach (var file in files)
        {
            var (headers, body) = Parse(await File.ReadAllTextAsync(file, Ct));
            Assert.Equal("alerts@example.com", headers["From"]);
            Assert.Equal("owner@example.com, office@example.com", headers["To"]);
            Assert.Equal("Tue, 10 Nov 2026 15:04:05 +0000", headers["Date"]);
            Assert.Equal("text/plain; charset=utf-8", headers["Content-Type"]);
            Assert.Equal("A caller reported a gas smell.\r\nCall back: +12175550123\r\n", body);
            subjects.Add(headers["Subject"]);
        }

        Assert.Equal(
            ["[SAFETY] Gas odour: call back now - Demo Plumbing", "[URGENT] Callback request: Active water leak - Demo Plumbing"],
            subjects.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Non_ascii_subject_is_encoded_and_decodes_back()
    {
        await Folder().SendAsync(Message("[URGENT] Booking - Café Plumbing"), Ct);

        var (headers, _) = Parse(await File.ReadAllTextAsync(Directory.GetFiles(_outbox).Single(), Ct));
        var subject = headers["Subject"];
        Assert.StartsWith("=?utf-8?B?", subject, StringComparison.Ordinal);
        Assert.Equal("[URGENT] Booking - Café Plumbing", Encoding.UTF8.GetString(Convert.FromBase64String(subject[10..^2])));
    }

    [Theory]
    [InlineData("Subject\r\nBcc: attacker@example.com", "owner@example.com")]
    [InlineData("Subject", "owner@example.com\nBcc: attacker@example.com")]
    public async Task Line_breaks_in_headers_are_rejected_and_nothing_is_written(string subject, string to)
    {
        var ex = await Assert.ThrowsAsync<EmailSendException>(() => Folder().SendAsync(new EmailMessage([to], subject, "body"), Ct));

        Assert.Equal(EmailFailure.Rejected, ex.Failure);
        Assert.False(Directory.Exists(_outbox) && Directory.EnumerateFiles(_outbox).Any());
    }

    [Fact]
    public async Task Message_without_recipients_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<EmailSendException>(() => Folder().SendAsync(new EmailMessage([], "Subject", "body"), Ct));

        Assert.Equal(EmailFailure.Rejected, ex.Failure);
    }

    [Fact]
    public async Task Unwritable_folder_is_reported_as_unavailable()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_outbox)!);
        await File.WriteAllTextAsync(_outbox, "a file where the folder should be", Ct);
        try
        {
            var ex = await Assert.ThrowsAsync<EmailSendException>(() => Folder().SendAsync(Message(), Ct));
            Assert.Equal(EmailFailure.Unavailable, ex.Failure);
        }
        finally
        {
            File.Delete(_outbox);
        }
    }

    [Fact]
    public async Task Fake_records_messages_and_can_fail_or_be_slow()
    {
        var fake = new FakeEmailSender();

        await fake.SendAsync(Message(), Ct);
        Assert.Single(fake.Sent);

        fake.Failing = EmailFailure.Throttled;
        var ex = await Assert.ThrowsAsync<EmailSendException>(() => fake.SendAsync(Message(), Ct));
        Assert.Equal(EmailFailure.Throttled, ex.Failure);
        Assert.Single(fake.Sent);
        Assert.Equal(2, fake.Attempts);

        fake.Reset();
        fake.Delay = TimeSpan.FromSeconds(30);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fake.SendAsync(Message(), cts.Token));
        Assert.Empty(fake.Sent);
    }
}
