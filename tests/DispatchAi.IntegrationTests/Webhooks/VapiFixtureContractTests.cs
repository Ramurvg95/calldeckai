using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using DispatchAi.Api.Webhooks;
using DispatchAi.Domain.Conversations;
using DispatchAi.Infrastructure.Telephony.Vapi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>
/// Task 6.5: the typed Vapi messages and the router, checked against every real (sanitised) payload in
/// <c>Fixtures/vapi/</c> (task 6.4). A new fixture is picked up automatically.
/// </summary>
public sealed class VapiFixtureContractTests(VapiFixtureContractTests.Hosts hosts) : IClassFixture<VapiFixtureContractTests.Hosts>
{
    private const string Secret = "contract-test-secret-5a7e";

    // The values the sanitizer leaves in every fixture (scripts/vapi-fixtures/sanitize.ts).
    private const string SeededPhoneNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string FictionalCaller = "+15555550123";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> AllFixtures() => Fixtures(_ => true);

    public static TheoryData<string> ToolCallFixtures() => Fixtures(type => type == VapiMessageParser.ToolCalls);

    public static TheoryData<string> ReportFixtures() => Fixtures(type => type == VapiMessageParser.EndOfCallReport);

    public static TheoryData<string> HandledFixtures() => Fixtures(IsHandled);

    public static TheoryData<string> UnhandledFixtures() => Fixtures(type => !IsHandled(type));

    private static bool IsHandled(string type) =>
        type is VapiMessageParser.AssistantRequest or VapiMessageParser.ToolCalls or VapiMessageParser.EndOfCallReport;

    private static TheoryData<string> Fixtures(Func<string, bool> ofType)
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(FixtureRoot, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (ofType(RawMessage(file).GetProperty("type").GetString()!))
            {
                data.Add(Path.GetRelativePath(FixtureRoot, file));
            }
        }

        return data;
    }

    private static JsonElement RawMessage(string file) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, file))).RootElement.GetProperty("message");

    private static VapiMessage Parse(string fixture) =>
        VapiMessageParser.Parse(JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRoot, fixture))).RootElement);

    [Fact]
    public void Every_message_type_seen_on_real_calls_has_a_fixture()
    {
        var types = AllFixtures().Select(row => RawMessage(row.Data).GetProperty("type").GetString()).ToHashSet();

        Assert.Superset(
            new HashSet<string?> { "assistant-request", "tool-calls", "end-of-call-report", "status-update", "speech-update", "conversation-update", "assistant.started" },
            types);
    }

    // --- parsing: every fixture ---

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void Every_fixture_parses_to_the_type_for_its_message_type_with_the_call_fields(string fixture)
    {
        var raw = RawMessage(fixture);
        var message = Parse(fixture);

        var expected = raw.GetProperty("type").GetString() switch
        {
            "assistant-request" => typeof(VapiAssistantRequest),
            "tool-calls" => typeof(VapiToolCalls),
            "end-of-call-report" => typeof(VapiEndOfCallReport),
            _ => typeof(VapiUnhandledMessage),
        };
        Assert.IsType(expected, message);
        Assert.Equal(raw.GetProperty("type").GetString(), message.Type);

        if (message is not VapiUnhandledMessage)
        {
            Assert.Equal(raw.GetProperty("call").GetProperty("id").GetString(), message.ProviderCallId);
            Assert.Equal(SeededPhoneNumberId, message.PhoneNumberId);
            Assert.Equal(FictionalCaller, message.CallerNumber);
            Assert.Equal("inboundPhoneCall", message.Call!.Type);
        }
    }

    [Theory]
    [MemberData(nameof(ToolCallFixtures))]
    public void Tool_calls_carry_every_call_with_its_id_name_and_arguments_object(string fixture)
    {
        var raw = RawMessage(fixture).GetProperty("toolCallList");
        var message = Assert.IsType<VapiToolCalls>(Parse(fixture));

        Assert.Equal(raw.EnumerateArray().Select(c => c.GetProperty("id").GetString()), message.ToolCallList.Select(c => c.Id));
        var call = Assert.Single(message.ToolCallList);
        Assert.Equal("capture_test_tool", call.Function.Name); // the test tool used on the recorded calls
        Assert.Equal(JsonValueKind.Object, call.Function.Arguments.ValueKind);
        Assert.Equal("hello", call.Function.ArgumentsObject().GetProperty("note").GetString());

        // live-transfer task 2.1: the (sanitised) control URL is read from call.monitor.
        Assert.Equal(RawMessage(fixture).GetProperty("call").GetProperty("monitor").GetProperty("controlUrl").GetString(), message.ControlUrl());
        Assert.Equal("https://redacted.example.invalid/", message.ControlUrl());
    }

    [Theory]
    [MemberData(nameof(ToolCallFixtures))]
    public void A_parsed_message_never_prints_its_control_url(string fixture)
    {
        var message = Assert.IsType<VapiToolCalls>(Parse(fixture));

        Assert.DoesNotContain("redacted.example.invalid", message.ToString(), StringComparison.Ordinal);
        Assert.Contains("[redacted]", message.Call!.ToString(), StringComparison.Ordinal);
    }

    // smoother-call-turns task 3.1: spec scenarios "Metrics stored from the report" and "Unmeasured latency is not zero".
    [Fact]
    public void The_recorded_report_gives_the_calls_turn_timing()
    {
        var latency = Assert.IsType<VapiEndOfCallReport>(Parse("tool-call-and-end-call/0005-end-of-call-report.json")).ToEndOfCallReport().Latency;

        // Turns of 1,892 and 944 ms; model and voice reported as 0 on a report without the "unmeasured" flag: unknown.
        Assert.Equal(new Application.Conversations.CallLatency(2, 1418, 1892, 334, 101, null, null), latency);
    }

    [Theory]
    [MemberData(nameof(ReportFixtures))]
    public void End_of_call_reports_map_to_the_application_report(string fixture)
    {
        var raw = RawMessage(fixture);
        var report = Assert.IsType<VapiEndOfCallReport>(Parse(fixture)).ToEndOfCallReport();

        Assert.Equal(raw.GetProperty("call").GetProperty("id").GetString(), report.ProviderCallId);
        Assert.Equal(FictionalCaller, report.CallerNumber);
        Assert.Equal(raw.GetProperty("startedAt").GetDateTimeOffset(), report.StartedAtUtc);
        Assert.Equal(raw.GetProperty("endedAt").GetDateTimeOffset(), report.EndedAtUtc);
        Assert.Equal(raw.GetProperty("endedReason").GetString(), report.EndedReason);

        // Exactly the caller's and the assistant's spoken turns, in order: no system prompt, tool calls or tool results.
        var spoken = raw.GetProperty("artifact").GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("role").GetString() is "user" or "bot")
            .Select(m => (m.GetProperty("role").GetString() == "user" ? Speaker.Caller : Speaker.Assistant, m.GetProperty("message").GetString()!.Trim()))
            .ToList();
        Assert.Equal(spoken, report.Transcript.Select(t => (t.Speaker, t.Text)));
        Assert.StartsWith("Hi. Thanks for calling Main Street Home Services.", report.Transcript[0].Text);
        Assert.Equal(Speaker.Assistant, report.Transcript[0].Speaker);
        Assert.True(report.Transcript.Zip(report.Transcript.Skip(1)).All(p => p.First.OffsetSeconds <= p.Second.OffsetSeconds));
        Assert.DoesNotContain(report.Transcript, t => t.Text.Contains("You are a test receptionist", StringComparison.Ordinal));
    }

    [Fact]
    public void The_reports_record_how_each_call_ended()
    {
        string? Ended(string fixture) => Assert.IsType<VapiEndOfCallReport>(Parse(fixture)).EndedReason;

        Assert.Equal("customer-ended-call", Ended(Path.Combine("default-server-messages", "0028-end-of-call-report.json")));
        Assert.Equal("assistant-ended-call", Ended(Path.Combine("tool-call-and-end-call", "0005-end-of-call-report.json")));
        Assert.Equal("assistant-ended-call", Ended(Path.Combine("tool-timeout", "0010-end-of-call-report.json")));
    }

    // --- parsing: shapes the fixtures do not cover ---

    [Fact]
    public void Tool_arguments_sent_as_a_json_string_are_read_as_an_object()
    {
        var message = (VapiToolCalls)VapiMessageParser.Parse(Json("""
            { "message": { "type": "tool-calls", "toolCallList": [ { "id": "tc1", "function": { "name": "x", "arguments": "{\"note\":\"hi\"}" } } ] } }
            """));

        Assert.Equal("hi", message.ToolCallList[0].Function.ArgumentsObject().GetProperty("note").GetString());
    }

    [Theory]
    [InlineData("""{ "message": { "type": "tool-calls", "toolCallList": [ { "id": "tc1", "function": { "name": "x" } } ] } }""")]
    [InlineData("""{ "message": { "type": "tool-calls", "toolCallList": [ { "id": "tc1", "function": { "name": "x", "arguments": "not json" } } ] } }""")]
    [InlineData("""{ "message": { "type": "tool-calls", "toolCallList": [ { "id": "tc1", "function": { "name": "x", "arguments": [1] } } ] } }""")]
    public void Missing_or_unusable_tool_arguments_are_an_empty_object(string body)
    {
        var arguments = ((VapiToolCalls)VapiMessageParser.Parse(Json(body))).ToolCallList[0].Function.ArgumentsObject();

        Assert.Equal(JsonValueKind.Object, arguments.ValueKind);
        Assert.Empty(arguments.EnumerateObject());
    }

    [Theory]
    [InlineData("""{ "nothing": "here" }""", "")]
    [InlineData("""{ "message": { "call": { "id": "c1" } } }""", "")]
    [InlineData("""{ "message": { "type": "transfer-destination-request" } }""", "transfer-destination-request")]
    public void A_body_without_a_handled_type_is_an_unhandled_message(string body, string type)
    {
        Assert.Equal(type, Assert.IsType<VapiUnhandledMessage>(VapiMessageParser.Parse(Json(body))).Type);
    }

    [Fact]
    public void A_handled_type_with_fields_of_the_wrong_shape_is_a_format_error_that_names_the_path_not_the_value()
    {
        var error = Assert.Throws<VapiMessageFormatException>(() =>
            VapiMessageParser.Parse(Json("""{ "message": { "type": "tool-calls", "toolCallList": "+15555550199" } }""")));

        Assert.Contains("toolCallList", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("5555550199", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_without_a_call_id_cannot_be_stored()
    {
        var report = (VapiEndOfCallReport)VapiMessageParser.Parse(Json("""{ "message": { "type": "end-of-call-report", "endedAt": "2026-10-30T18:00:00Z" } }"""));

        Assert.Throws<VapiMessageFormatException>(report.ToEndOfCallReport);
    }

    // --- routing, through the real endpoint ---

    [Theory]
    [MemberData(nameof(UnhandledFixtures))]
    public async Task Unhandled_types_are_acknowledged_with_an_empty_object_and_touch_nothing(string fixture)
    {
        var (client, handlers, storage) = hosts.WithHandlers();
        var storageCallsBefore = storage.Calls;

        using var response = await client.SendAsync(Post(File.ReadAllText(Path.Combine(FixtureRoot, fixture))), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync(Ct));
        Assert.Empty(handlers.Received);
        Assert.Equal(storageCallsBefore, storage.Calls);
    }

    [Theory]
    [MemberData(nameof(HandledFixtures))]
    public async Task Handled_types_reach_exactly_their_handler_with_the_parsed_message(string fixture)
    {
        var raw = RawMessage(fixture);
        var type = raw.GetProperty("type").GetString();
        var (client, handlers, _) = hosts.WithHandlers();

        using var response = await client.SendAsync(Post(File.ReadAllText(Path.Combine(FixtureRoot, fixture))), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($$"""{"handled_by":"{{type}}"}""", await response.Content.ReadAsStringAsync(Ct));
        var received = Assert.Single(handlers.Received);
        Assert.Equal(type, received.Type);
        Assert.Equal(raw.GetProperty("call").GetProperty("id").GetString(), received.ProviderCallId);
    }

    [Fact]
    public void The_app_registers_a_handler_for_every_handled_type()
    {
        using var scope = hosts.App.Services.CreateScope();

        Assert.IsType<VapiAssistantRequestHandler>(scope.ServiceProvider.GetRequiredService<IVapiMessageHandler<VapiAssistantRequest>>());
        Assert.IsType<VapiToolCallsHandler>(scope.ServiceProvider.GetRequiredService<IVapiMessageHandler<VapiToolCalls>>());
        Assert.IsType<VapiEndOfCallReportHandler>(scope.ServiceProvider.GetRequiredService<IVapiMessageHandler<VapiEndOfCallReport>>());
    }

    [Fact]
    public async Task A_handled_type_with_fields_of_the_wrong_shape_is_400()
    {
        var (client, handlers, _) = hosts.WithHandlers();

        using var response = await client.SendAsync(Post("""{ "message": { "type": "end-of-call-report", "artifact": { "messages": 5 } } }"""), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(handlers.Received);
    }

    /// <summary>
    /// One host shared by every test case: starting one per case runs out of inotify instances (each host watches its
    /// configuration files). Cases of one class run one at a time, so the shared recorder is reset per case.
    /// </summary>
    public sealed class Hosts : IDisposable
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private readonly WebApplicationFactory<Program> _withHandlers;
        private readonly RecordingHandlers _handlers = new();
        private readonly VapiWebhookTests.StorageTrap _storage = VapiWebhookTests.StorageTrap.Create();
        private readonly Lazy<HttpClient> _withHandlersClient;

        public Hosts()
        {
            _withHandlers = _root.WithWebHostBuilder(host =>
            {
                host.UseSetting("Vapi:WebhookSecret", Secret);
                host.ConfigureServices(services =>
                {
                    services.AddSingleton(_storage.Client);
                    services.AddSingleton<IVapiMessageHandler<VapiAssistantRequest>>(_handlers);
                    services.AddSingleton<IVapiMessageHandler<VapiToolCalls>>(_handlers);
                    services.AddSingleton<IVapiMessageHandler<VapiEndOfCallReport>>(_handlers);
                });
            });
            _withHandlersClient = new(_withHandlers.CreateClient);
        }

        /// <summary>The app with its own registrations, for inspecting them (no requests are sent to it).</summary>
        public WebApplicationFactory<Program> App => _root;

        public (HttpClient Client, RecordingHandlers Handlers, VapiWebhookTests.StorageTrap Storage) WithHandlers()
        {
            _handlers.Clear();
            return (_withHandlersClient.Value, _handlers, _storage);
        }

        public void Dispose()
        {
            _withHandlers.Dispose();
            _root.Dispose();
        }
    }

    private static HttpRequestMessage Post(string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        return request;
    }

    private static JsonElement Json(string body) => JsonDocument.Parse(body).RootElement;

    public sealed class RecordingHandlers :
        IVapiMessageHandler<VapiAssistantRequest>, IVapiMessageHandler<VapiToolCalls>, IVapiMessageHandler<VapiEndOfCallReport>
    {
        private readonly ConcurrentQueue<VapiMessage> _received = new();

        public IReadOnlyCollection<VapiMessage> Received => _received;

        public void Clear() => _received.Clear();

        public Task<IResult> HandleAsync(VapiAssistantRequest message, CancellationToken cancellationToken) => Record(message);

        public Task<IResult> HandleAsync(VapiToolCalls message, CancellationToken cancellationToken) => Record(message);

        public Task<IResult> HandleAsync(VapiEndOfCallReport message, CancellationToken cancellationToken) => Record(message);

        private Task<IResult> Record(VapiMessage message)
        {
            _received.Enqueue(message);
            return Task.FromResult(Results.Json(new { handled_by = message.Type }));
        }
    }
}
