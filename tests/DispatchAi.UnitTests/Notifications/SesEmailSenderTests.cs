using System.Net;
using System.Reflection;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using DispatchAi.Application.Notifications;
using DispatchAi.Infrastructure.Notifications;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Notifications;

/// <summary>Notifications task 5.1: the SES adapter against a stubbed client. No request reaches AWS.</summary>
public sealed class SesEmailSenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An <see cref="IAmazonSimpleEmailServiceV2"/> that answers only <c>SendEmailAsync</c>.</summary>
    public class StubSes : DispatchProxy
    {
        public List<SendEmailRequest> Requests { get; } = [];

        public Func<SendEmailRequest, CancellationToken, Task<SendEmailResponse>> Answer { get; set; } =
            (_, _) => Task.FromResult(new SendEmailResponse { MessageId = "m-1" });

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAmazonSimpleEmailServiceV2.SendEmailAsync))
            {
                var request = (SendEmailRequest)args![0]!;
                Requests.Add(request);
                return Answer(request, (CancellationToken)args[1]!);
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private static (SesEmailSender Sender, StubSes Ses) Create()
    {
        var client = DispatchProxy.Create<IAmazonSimpleEmailServiceV2, StubSes>();
        var sender = new SesEmailSender(client, Options.Create(new NotificationOptions { FromAddress = "alerts@example.com" }));
        return (sender, (StubSes)(object)client);
    }

    private static readonly EmailMessage Message = new(["owner@example.com", "office@example.com"], "[SAFETY] Gas odor: call back now - Café", "Line one\nLine two\n");

    [Fact]
    public async Task Sends_plain_text_utf8_from_the_verified_address_to_every_recipient()
    {
        var (sender, ses) = Create();

        await sender.SendAsync(Message, Ct);

        var request = Assert.Single(ses.Requests);
        Assert.Equal("alerts@example.com", request.FromEmailAddress);
        Assert.Equal(["owner@example.com", "office@example.com"], request.Destination.ToAddresses);
        Assert.Equal(("[SAFETY] Gas odor: call back now - Café", "UTF-8"), (request.Content.Simple.Subject.Data, request.Content.Simple.Subject.Charset));
        Assert.Equal(("Line one\nLine two\n", "UTF-8"), (request.Content.Simple.Body.Text.Data, request.Content.Simple.Body.Text.Charset));
        Assert.Null(request.Content.Simple.Body.Html);
    }

    public static TheoryData<string, EmailFailure> Errors() => new()
    {
        { "throttled", EmailFailure.Throttled },
        { "limit", EmailFailure.Throttled },
        { "rejected", EmailFailure.Rejected },
        { "unverified", EmailFailure.Rejected },
        { "paused", EmailFailure.Rejected },
        { "bad request", EmailFailure.Rejected },
        { "server error", EmailFailure.Unavailable },
        { "network", EmailFailure.Unavailable },
        { "client", EmailFailure.Unavailable },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public async Task Service_errors_map_to_failure_classes(string error, EmailFailure expected)
    {
        var (sender, ses) = Create();
        Exception thrown = error switch
        {
            "throttled" => new TooManyRequestsException("slow down"),
            "limit" => new LimitExceededException("daily quota"),
            "rejected" => new MessageRejectedException("Email address is not verified: owner@example.com"),
            "unverified" => new MailFromDomainNotVerifiedException("not verified"),
            "paused" => new SendingPausedException("paused"),
            "bad request" => new BadRequestException("bad"),
            "server error" => new AmazonSimpleEmailServiceV2Exception("internal", ErrorType.Receiver, "InternalFailure", "r-1", HttpStatusCode.InternalServerError),
            "network" => new HttpRequestException("connection refused"),
            _ => new AmazonClientException("no credentials"),
        };
        ses.Answer = (_, _) => Task.FromException<SendEmailResponse>(thrown);

        var ex = await Assert.ThrowsAsync<EmailSendException>(() => sender.SendAsync(Message, Ct));

        Assert.Equal(expected, ex.Failure);
        Assert.DoesNotContain("owner@example.com", ex.Message, StringComparison.Ordinal); // the message names a class only
    }

    [Fact]
    public async Task Our_own_timeout_stays_a_cancellation()
    {
        var (sender, ses) = Create();
        ses.Answer = async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return new SendEmailResponse();
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(Message, timeout.Token));
    }

    [Fact]
    public async Task Message_without_recipients_is_rejected_without_calling_ses()
    {
        var (sender, ses) = Create();

        var ex = await Assert.ThrowsAsync<EmailSendException>(() => sender.SendAsync(Message with { To = [] }, Ct));

        Assert.Equal(EmailFailure.Rejected, ex.Failure);
        Assert.Empty(ses.Requests);
    }
}
