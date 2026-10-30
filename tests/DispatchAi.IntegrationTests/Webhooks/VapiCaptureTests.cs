using System.Net;
using System.Text;
using System.Text.Json;
using DispatchAi.Api.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>Task 6.3: the temporary, Development-only capture mode and test assistant.</summary>
public sealed class VapiCaptureTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private const string Secret = "capture-test-secret-1234";

    private readonly string _captures = Directory.CreateTempSubdirectory("dispatch-captures-").FullName;

    public void Dispose() => Directory.Delete(_captures, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client(bool captureMode) => factory.WithWebHostBuilder(host =>
    {
        host.UseSetting("Vapi:WebhookSecret", Secret);
        host.UseSetting("Vapi:CaptureMode", captureMode ? "true" : "false");
        host.UseSetting("Vapi:CaptureDirectory", _captures);
    }).CreateClient();

    private static HttpRequestMessage Post(string body, string? secret = Secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (secret is not null)
        {
            request.Headers.Add(VapiWebhookOptions.SecretHeaderName, secret);
        }

        return request;
    }

    private const string AssistantRequest = """{ "message": { "type": "assistant-request", "call": { "id": "call_abc" } } }""";

    [Fact]
    public async Task Assistant_request_gets_the_test_assistant_with_recording_off()
    {
        using var response = await Client(captureMode: true).SendAsync(Post(AssistantRequest), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var assistant = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("assistant");
        Assert.Contains("I'm an AI assistant", assistant.GetProperty("firstMessage").GetString());
        Assert.Equal("openai", assistant.GetProperty("model").GetProperty("provider").GetString());
        Assert.Equal("system", assistant.GetProperty("model").GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.False(assistant.GetProperty("artifactPlan").GetProperty("recordingEnabled").GetBoolean());
        Assert.False(assistant.TryGetProperty("silenceTimeoutSeconds", out _));
    }

    [Fact]
    public async Task With_a_public_url_the_test_assistant_has_a_tool_carrying_the_secret_and_end_call()
    {
        var client = factory.WithWebHostBuilder(host =>
        {
            host.UseSetting("Vapi:WebhookSecret", Secret);
            host.UseSetting("Vapi:CaptureMode", "true");
            host.UseSetting("Vapi:CaptureDirectory", _captures);
            host.UseSetting("Vapi:CapturePublicUrl", "https://example-tunnel.trycloudflare.com/");
        }).CreateClient();

        using var response = await client.SendAsync(Post(AssistantRequest), Ct);

        var assistant = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("assistant");
        var tools = assistant.GetProperty("model").GetProperty("tools");
        Assert.Equal(["function", "endCall"], tools.EnumerateArray().Select(t => t.GetProperty("type").GetString()));
        var server = tools[0].GetProperty("server");
        Assert.Equal("https://example-tunnel.trycloudflare.com/webhooks/vapi", server.GetProperty("url").GetString());
        Assert.Equal(Secret, server.GetProperty("headers").GetProperty(VapiWebhookOptions.SecretHeaderName).GetString());
        Assert.Equal(["tool-calls", "status-update", "end-of-call-report"], assistant.GetProperty("serverMessages").EnumerateArray().Select(m => m.GetString()));
    }

    [Theory]
    [InlineData("""{ "message": { "type": "tool-calls", "toolCallList": [ { "id": "tc1" }, { "id": "tc2" } ] } }""")]
    [InlineData("""{ "message": { "type": "tool-calls", "toolWithToolCallList": [ { "toolCall": { "id": "tc1" } }, { "toolCall": { "id": "tc2" } } ] } }""")]
    public async Task Tool_calls_get_one_result_per_call(string body)
    {
        using var response = await Client(captureMode: true).SendAsync(Post(body), Ct);

        var results = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("results");
        Assert.Equal(["tc1", "tc2"], results.EnumerateArray().Select(r => r.GetProperty("toolCallId").GetString()));
        Assert.All(results.EnumerateArray(), r => Assert.False(r.TryGetProperty("error", out _)));
    }

    [Fact]
    public async Task A_capture_tool_delay_holds_the_reply()
    {
        var client = factory.WithWebHostBuilder(host =>
        {
            host.UseSetting("Vapi:WebhookSecret", Secret);
            host.UseSetting("Vapi:CaptureMode", "true");
            host.UseSetting("Vapi:CaptureDirectory", _captures);
            host.UseSetting("Vapi:CaptureToolDelaySeconds", "1");
        }).CreateClient();
        var waited = System.Diagnostics.Stopwatch.StartNew();

        using var response = await client.SendAsync(Post("""{ "message": { "type": "tool-calls", "toolCallList": [ { "id": "tc1" } ] } }"""), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(waited.Elapsed >= TimeSpan.FromSeconds(0.9), $"Answered after {waited.Elapsed}.");

        using var assistant = await client.SendAsync(Post(AssistantRequest), Ct);
        var silence = JsonDocument.Parse(await assistant.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("assistant").GetProperty("silenceTimeoutSeconds");
        Assert.Equal(61, silence.GetInt32());
    }

    [Fact]
    public async Task Every_authenticated_message_is_saved_unchanged_and_named_by_type()
    {
        var client = Client(captureMode: true);
        const string report = """{ "message": { "type": "end-of-call-report", "endedReason": "customer-ended-call" } }""";

        using (await client.SendAsync(Post(AssistantRequest), Ct)) { }
        using var second = await client.SendAsync(Post(report), Ct);

        Assert.Equal("{}", await second.Content.ReadAsStringAsync(Ct));
        var files = Directory.GetFiles(_captures).Order().ToList();
        Assert.Equal(2, files.Count);
        Assert.EndsWith("-0001-assistant-request.json", files[0]);
        Assert.EndsWith("-0002-end-of-call-report.json", files[1]);
        Assert.Equal(report, await File.ReadAllTextAsync(files[1], Ct));
    }

    [Theory]
    [InlineData("""{ "message": { "type": "../../etc/passwd" } }""")]
    [InlineData("""{ "nothing": "here" }""")]
    public async Task Unexpected_or_missing_type_is_saved_under_a_safe_name(string body)
    {
        using (await Client(captureMode: true).SendAsync(Post(body), Ct)) { }

        Assert.EndsWith("-unknown.json", Assert.Single(Directory.GetFiles(_captures)));
    }

    [Fact]
    public async Task Unauthenticated_and_malformed_requests_are_never_saved()
    {
        var client = Client(captureMode: true);

        using var noSecret = await client.SendAsync(Post(AssistantRequest, secret: null), Ct);
        using var malformed = await client.SendAsync(Post("{ not json"), Ct);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest), (noSecret.StatusCode, malformed.StatusCode));
        Assert.Empty(Directory.GetFiles(_captures));
    }

    [Fact]
    public async Task With_capture_mode_off_nothing_is_saved_and_no_assistant_is_returned()
    {
        using var response = await Client(captureMode: false).SendAsync(Post(AssistantRequest), Ct);

        Assert.Equal("{}", await response.Content.ReadAsStringAsync(Ct));
        Assert.Empty(Directory.GetFiles(_captures));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Capture_mode_is_never_active_outside_development(string environment)
    {
        var capture = new VapiCapture(new Environment(environment), Options.Create(new VapiWebhookOptions { CaptureMode = true }));

        Assert.False(capture.IsActive);
        Assert.True(new VapiCapture(new Environment("Development"), Options.Create(new VapiWebhookOptions { CaptureMode = true })).IsActive);
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "DispatchAi.Api";

        public string ContentRootPath { get; set; } = System.IO.Path.GetTempPath();

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
