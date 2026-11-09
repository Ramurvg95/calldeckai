using DispatchAi.Application.Messaging;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Messaging;

/// <summary>
/// Stage 1 sender (design T2): writes each text as a readable <c>.sms.txt</c> file to the outbox folder, so nothing
/// leaves the machine. The folder holds caller details and is git-ignored.
/// </summary>
public sealed class FolderTextSender(IOptions<MessagingOptions> options, TimeProvider time) : ITextSender
{
    public const string SenderName = "folder";

    public string Name => SenderName;

    public async Task SendAsync(TextMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var now = time.GetUtcNow();
        try
        {
            Directory.CreateDirectory(options.Value.OutboxDirectory);
            var path = Path.Combine(options.Value.OutboxDirectory, $"{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.sms.txt");
            await File.WriteAllTextAsync(path, $"To: {message.To}\nDate: {now:O}\n\n{message.Body}\n", cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new TextSendException(TextFailure.Unavailable, exception);
        }
    }
}
