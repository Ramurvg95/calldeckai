using System.Net;
using System.Text;
using System.Text.Json;
using DispatchAi.Application.Messaging;
using DispatchAi.Infrastructure;
using DispatchAi.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DispatchAi.UnitTests.Messaging;

/// <summary>telnyx-texts task 1.1: the Telnyx adapter against a stub handler. No request leaves the machine.</summary>
public sealed class TelnyxTextSenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TextMessage Message = new("+15555550123", "Hyderabad House via Calldeck AI: your order C-101 is ready for pickup. Reply STOP to opt out.");

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return await answer(request, cancellationToken);
        }
    }

    private static (TelnyxTextSender Sender, Stub Stub) Create(HttpStatusCode status, string body = "{}", TelnyxOptions? settings = null)
    {
        var stub = new Stub((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        return (new TelnyxTextSender(new HttpClient(stub), Options.Create(settings ?? Settings())), stub);
    }

    private static TelnyxOptions Settings() => new() { ApiKey = "KEY-for-tests-" + Guid.NewGuid().ToString("N"), From = "+18555550100" };

    [Fact]
    public async Task Posts_json_to_the_messages_endpoint_with_a_bearer_key()
    {
        var settings = Settings();
        var (sender, stub) = Create(HttpStatusCode.OK, """{ "data": { "id": "x" } }""", settings);

        await sender.SendAsync(Message, Ct);

        var (request, body) = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.telnyx.com/v2/messages", request.RequestUri!.ToString());
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal(("Bearer", settings.ApiKey), (request.Headers.Authorization!.Scheme, request.Headers.Authorization.Parameter));
        using var json = JsonDocument.Parse(body);
        Assert.Equal(("+18555550100", Message.To, Message.Body), (json.RootElement.GetProperty("from").GetString(), json.RootElement.GetProperty("to").GetString(), json.RootElement.GetProperty("text").GetString()));
        Assert.False(json.RootElement.TryGetProperty("messaging_profile_id", out _));
    }

    [Fact]
    public async Task A_messaging_profile_is_sent_when_configured()
    {
        var settings = Settings();
        settings.MessagingProfileId = "400a1b2c-0000-4000-8000-000000000001";
        var (sender, stub) = Create(HttpStatusCode.OK, settings: settings);

        await sender.SendAsync(Message, Ct);

        using var json = JsonDocument.Parse(Assert.Single(stub.Requests).Body);
        Assert.Equal(settings.MessagingProfileId, json.RootElement.GetProperty("messaging_profile_id").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{ "errors": [ { "code": "40300", "title": "Blocked due to STOP message", "detail": "Messages cannot be sent from +18555550100 to +15555550123 due to an existing block rule." } ] }""", TextFailure.OptedOut)]
    [InlineData(HttpStatusCode.Forbidden, """{ "errors": [ { "code": 40300, "title": "Forbidden", "detail": "due to an existing block rule" } ] }""", TextFailure.OptedOut)] // code as a number, detail only
    [InlineData(HttpStatusCode.Forbidden, """{ "errors": [ { "code": "40300", "title": "Number not assigned to messaging profile" } ] }""", TextFailure.Rejected)] // the legacy meaning: never an opt-out
    [InlineData(HttpStatusCode.BadRequest, """{ "errors": [ { "code": "40310", "title": "Invalid 'to' address", "detail": "The 'to' address should be a single valid number." } ] }""", TextFailure.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, """{ "errors": [ { "code": "40329", "title": "Tollfree number is not verified." } ] }""", TextFailure.Rejected)]
    [InlineData(HttpStatusCode.TooManyRequests, """{ "errors": [ { "code": "10011", "title": "Too many requests" } ] }""", TextFailure.Throttled)]
    [InlineData(HttpStatusCode.InternalServerError, "oops", TextFailure.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", TextFailure.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, """{ "errors": [ { "code": "20008", "title": "Invalid API Key" } ] }""", TextFailure.Rejected)]
    public async Task Errors_map_to_failure_classes_without_keeping_telnyxs_text(HttpStatusCode status, string body, TextFailure expected)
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
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var settings = Settings();
        settings.TimeoutMilliseconds = 100;
        var sender = new TelnyxTextSender(new HttpClient(stub), Options.Create(settings));

        Assert.Equal(TextFailure.Unavailable, (await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct))).Failure);
    }

    [Fact]
    public async Task An_unreachable_service_is_unavailable()
    {
        var sender = new TelnyxTextSender(new HttpClient(new Stub((_, _) => throw new HttpRequestException("refused"))), Options.Create(Settings()));

        Assert.Equal(TextFailure.Unavailable, (await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct))).Failure);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Missing_settings_send_nothing(bool noKey, bool noFrom)
    {
        var settings = Settings();
        settings.ApiKey = noKey ? null : settings.ApiKey;
        settings.From = noFrom ? "" : settings.From;
        var (sender, stub) = Create(HttpStatusCode.OK, settings: settings);

        Assert.Equal(TextFailure.Rejected, (await Assert.ThrowsAsync<TextSendException>(() => sender.SendAsync(Message, Ct))).Failure);
        Assert.Empty(stub.Requests);
    }

    // The switch: Messaging:Sender = telnyx picks this sender with the Messaging:Telnyx settings.
    [Fact]
    public void The_sender_setting_selects_telnyx()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Sender"] = "telnyx",
            ["Messaging:Telnyx:ApiKey"] = "KEY-x",
            ["Messaging:Telnyx:From"] = "+18555550100",
        }).Build();
        using var services = new ServiceCollection().AddLogging().AddDispatchAiInfrastructure(configuration, requireReviewedSafetyRules: false).BuildServiceProvider();

        var sender = services.GetRequiredService<ITextSender>();

        Assert.Equal("telnyx", sender.Name);
        Assert.Equal("+18555550100", services.GetRequiredService<IOptions<TelnyxOptions>>().Value.From);
    }
}
