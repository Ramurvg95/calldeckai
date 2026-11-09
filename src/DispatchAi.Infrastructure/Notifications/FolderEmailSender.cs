using System.Globalization;
using System.Text;
using DispatchAi.Application.Notifications;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Notifications;

/// <summary>
/// Stage 1 sender (design N1): writes each message as a <c>.eml</c> file to the outbox folder, so nothing leaves the
/// machine and the owner can open alerts in any mail program. The folder holds caller details and is git-ignored.
/// </summary>
public sealed class FolderEmailSender(IOptions<NotificationOptions> options, TimeProvider time) : IEmailSender
{
    public const string SenderName = "folder";

    public string Name => SenderName;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var now = time.GetUtcNow();
        var content = Render(message, settings.FromAddress, now);
        try
        {
            Directory.CreateDirectory(settings.OutboxDirectory);
            var name = $"{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.eml";
            await File.WriteAllTextAsync(Path.Combine(settings.OutboxDirectory, name), content, new UTF8Encoding(false), cancellationToken);
        }
        catch (IOException ex)
        {
            throw new EmailSendException(EmailFailure.Unavailable, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new EmailSendException(EmailFailure.Unavailable, ex);
        }
    }

    /// <summary>An RFC 5322 message: plain text, UTF-8, a non-ASCII subject as an RFC 2047 encoded word.</summary>
    public static string Render(EmailMessage message, string from, DateTimeOffset now)
    {
        if (message.To.Count == 0)
        {
            throw new EmailSendException(EmailFailure.Rejected);
        }

        foreach (var header in message.To.Append(message.Subject).Append(from))
        {
            if (header.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                throw new EmailSendException(EmailFailure.Rejected); // header injection
            }
        }

        var body = message.Body.ReplaceLineEndings("\r\n");
        var text = new StringBuilder()
            .Append("From: ").Append(from).Append("\r\n")
            .Append("To: ").AppendJoin(", ", message.To).Append("\r\n")
            .Append("Subject: ").Append(EncodeHeader(message.Subject)).Append("\r\n")
            .Append("Date: ").Append(now.ToString("ddd, dd MMM yyyy HH:mm:ss +0000", CultureInfo.InvariantCulture)).Append("\r\n")
            .Append("Message-ID: <").Append(Guid.NewGuid().ToString("N")).Append("@dispatch-ai.local>\r\n")
            .Append("MIME-Version: 1.0\r\n")
            .Append("Content-Type: text/plain; charset=utf-8\r\n")
            .Append("Content-Transfer-Encoding: 8bit\r\n")
            .Append("\r\n")
            .Append(body);
        if (!body.EndsWith("\r\n", StringComparison.Ordinal))
        {
            text.Append("\r\n");
        }

        return text.ToString();
    }

    private static string EncodeHeader(string value) =>
        value.All(char.IsAscii) ? value : $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}?=";
}
