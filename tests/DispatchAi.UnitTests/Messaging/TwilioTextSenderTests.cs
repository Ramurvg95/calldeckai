using System.Net;
using System.Text;
using DispatchAi.Application.Messaging;
using DispatchAi.Infrastructure.Messaging;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Messaging;

/// <summary>Caller-confirmations task 4.1: the Twilio adapter against a stub handler. No request leaves the machine.</summary>
public sealed class TwilioTextSenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TextMessage Message = new("+15555550123", "Main Street Home Services: your appointment is confirmed.");

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return await answer(request, cancellationToken);
        }
    }

    private static (TwilioTextSender Sender, Stub Stub) Create(HttpStatusCode status, string body = "{}", TwilioOptions? settings = null)
    {
        var stub = new Stub((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        return (new TwilioTextSender(new HttpClient(stub), Options.Create(settings ?? Settings())), stub);
    }

    private static TwilioOptions Settings() => new()
    {
        AccountSid = "AC0000000000000000000000000000test",
        ApiKeySid = "SK0000000000000000000000000000test",
        ApiKeySecret = "secret-for-tests-" + Guid.NewGuid().ToString("N"),
        From = "+14015550100",
    };

    [Fact]
    public async Task Posts_the_form_to_the_messages_endpoint_with_basic_auth()
    {
        var settings = Settings();
        var (sender, stub) = Create(HttpStatusCode.Created, settings: settings);

        await sender.SendAsync(Message, Ct);

        var (request, body) = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.twilio.com/2010-04-01/Accounts/AC0000000000000000000000000000test/Messages.json", request.RequestUri!.ToString());
        Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
        var form = body.Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
        Assert.Equal((Message.To, Message.Body, "+14015550100"), (form["To"], form["Body"], form["From"]));
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal($"{settings.ApiKeySid}:{settings.ApiKeySecret}", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
    }

    [Fact]
    public async Task A_messaging_service_replaces_the_from_number()
    {
        var settings = Settings();
        settings.MessagingServiceSid = "MG0000000000000000000000000000test";
        var (sender, stub) = Create(HttpStatusCode.Created, settings: settings);

        await sender.SendAsync(Message, Ct);

        var body = Assert.Single(stub.Requests).Body;
        Assert.Contains("MessagingServiceSid=MG0000000000000000000000000000test", body, StringComparison.Ordinal);
        Assert.DoesNotContain("From=", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{ "code": 21211, "message": "The 'To' number +15555550123 is not a valid phone number.", "status": 400 }""", TextFailure.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, """{ "code": 21614, "message": "'To' number is not a valid mobile number", "status": 400 }""", TextFailure.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, """{ "code": 21610, "message": "Attempt to send to unsubscribed recipient", "status": 400 }""", TextFailure.OptedOut)]
    [InlineData(HttpStatusCode.TooManyRequests, """{ "code": 20429, "message": "Too Many Requests", "status": 429 }""", TextFailure.Throttled)]
    [InlineData(HttpStatusCode.InternalServerError, "oops", TextFailure.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", TextFailure.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, """{ "code": 20003, "message": "Authenticate", "status": 401 }""", TextFailure.Rejected)]
    public async Task Errors_map_to_failure_classes_without_keeping_twilios_text(HttpStatusCode status, string body, TextFailure expected)
    {
        var (sender, _) = Create(status, body);

        var ex = await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct));

        Assert.Equal(expected, ex.Failure);
        Assert.DoesNotContain("5555550123", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_slow_service_times_out_as_unavailable()
    {
        var stub = new Stub(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return new HttpResponseMessage(HttpStatusCode.Created);
        });
        var settings = Settings();
        settings.TimeoutMilliseconds = 100;
        var sender = new TwilioTextSender(new HttpClient(stub), Options.Create(settings));

        Assert.Equal(TextFailure.Unavailable, (await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct))).Failure);
    }

    [Fact]
    public async Task An_unreachable_service_is_unavailable()
    {
        var sender = new TwilioTextSender(new HttpClient(new Stub((_, _) => throw new HttpRequestException("refused"))), Options.Create(Settings()));

        Assert.Equal(TextFailure.Unavailable, (await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct))).Failure);
    }

    [Fact]
    public async Task Missing_credentials_send_nothing()
    {
        var settings = Settings();
        settings.ApiKeySecret = null;
        var (sender, stub) = Create(HttpStatusCode.Created, settings: settings);

        Assert.Equal(TextFailure.Rejected, (await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct))).Failure);
        Assert.Empty(stub.Requests);
    }
}
