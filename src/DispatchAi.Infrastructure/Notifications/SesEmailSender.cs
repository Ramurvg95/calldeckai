using System.Net.Sockets;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using DispatchAi.Application.Notifications;
using Microsoft.Extensions.Options;

namespace DispatchAi.Infrastructure.Notifications;

/// <summary>
/// Stage 2 sender (design N1): Amazon SES API v2 <c>SendEmail</c>, plain text in UTF-8, from the verified
/// <see cref="NotificationOptions.FromAddress"/>. SES errors become <see cref="EmailSendException"/> classes; the
/// message and the addresses are never part of an exception or a log.
/// </summary>
public sealed class SesEmailSender(IAmazonSimpleEmailServiceV2 client, IOptions<NotificationOptions> options) : IEmailSender
{
    public const string SenderName = "ses";

    private const string Utf8 = "UTF-8";

    public string Name => SenderName;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.To.Count == 0)
        {
            throw new EmailSendException(EmailFailure.Rejected);
        }

        var request = new SendEmailRequest
        {
            FromEmailAddress = options.Value.FromAddress,
            Destination = new Destination { ToAddresses = [.. message.To] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = message.Subject, Charset = Utf8 },
                    Body = new Body { Text = new Content { Data = message.Body, Charset = Utf8 } },
                },
            },
        };

        try
        {
            await client.SendEmailAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // our own timeout: the service records it as such
        }
        catch (Exception exception) when (Classify(exception) is { } failure)
        {
            throw new EmailSendException(failure, exception);
        }
    }

    /// <summary>Retrying helps for throttling and outages, not for a refused message or an unverified identity.</summary>
    public static EmailFailure? Classify(Exception exception) => exception switch
    {
        TooManyRequestsException or LimitExceededException => EmailFailure.Throttled,
        MessageRejectedException or MailFromDomainNotVerifiedException or AccountSuspendedException or SendingPausedException
            or BadRequestException or NotFoundException => EmailFailure.Rejected,
        AmazonServiceException { StatusCode: >= System.Net.HttpStatusCode.InternalServerError } => EmailFailure.Unavailable,
        AmazonServiceException => EmailFailure.Rejected, // any other 4xx: our request or account, not the network
        AmazonClientException or HttpRequestException or SocketException or IOException or TimeoutException or OperationCanceledException => EmailFailure.Unavailable,
        _ => null,
    };
}
