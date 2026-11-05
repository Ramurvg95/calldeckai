using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Api.Webhooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>
/// Task 7.6: the webhook with DynamoDB unreachable, as when the emulator is stopped (the host points at a local port
/// nothing listens on, so every request is refused). Before this task, <c>check_availability</c> answered HTTP 500
/// after 128 s, long after Vapi's 20 s timeout. Budgets are 1 s here.
/// </summary>
public sealed class StorageDownTests(StorageDownTests.Host host) : IClassFixture<StorageDownTests.Host>
{
    private const string Secret = "storage-down-test-secret-2b7c";
    private const int BudgetMilliseconds = 1000;

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Check_availability_returns_200_and_an_error_that_suggests_a_callback()
    {
        var timer = Stopwatch.StartNew();
        var (status, body) = await PostAsync(ToolCalls(("tc1", "check_availability", "{}")));
        timer.Stop();

        Assert.Equal(HttpStatusCode.OK, status);
        var result = Assert.Single(body.GetProperty("results").EnumerateArray());
        Assert.Equal("tc1", result.GetProperty("toolCallId").GetString());
        Assert.False(result.TryGetProperty("result", out _));
        Assert.Contains("callback", result.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("capture_lead", result.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(BudgetMilliseconds * 3), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
    }

    [Fact]
    public async Task A_danger_report_still_gets_the_safety_script()
    {
        var (status, body) = await PostAsync(ToolCalls(("tc1", "intake_update", """{ "statement": "there are sparks coming out of my outlet" }""")));

        Assert.Equal(HttpStatusCode.OK, status);
        var result = JsonDocument.Parse(body.GetProperty("results")[0].GetProperty("result").GetString()!).RootElement;
        Assert.Equal("safety", result.GetProperty("action").GetString());
        Assert.Contains("call 911", result.GetProperty("script").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_call_in_the_message_gets_its_own_answer()
    {
        var (status, body) = await PostAsync(ToolCalls(
            ("a", "intake_update", """{ "statement": "my kitchen drain is clogged" }"""),
            ("b", "book_appointment", """{ "slotId": "slot_1", "name": "Pat", "address": "1 Main St 62701" }"""),
            ("c", "capture_lead", """{ "name": "Pat" }"""),
            ("d", "delete_everything", "{}")));

        Assert.Equal(HttpStatusCode.OK, status);
        var results = body.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(["a", "b", "c", "d"], results.Select(r => r.GetProperty("toolCallId").GetString()));
        Assert.All(results, r => Assert.True(r.TryGetProperty("error", out _)));
        Assert.Contains("call 911", results[0].GetProperty("error").GetString(), StringComparison.Ordinal); // the intake fallback
        Assert.Contains("Do not say it is booked", results[1].GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_assistant_request_is_declined_politely_in_time()
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "tool-call-and-end-call", "0001-assistant-request.json")))!;

        var timer = Stopwatch.StartNew();
        var (status, response) = await PostAsync(body);
        timer.Stop();

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(VapiAssistantRequestHandler.NotReadyMessage, response.GetProperty("error").GetString());
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(BudgetMilliseconds * 3), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
    }

    private static JsonNode ToolCalls(params (string Id, string Name, string ArgumentsJson)[] calls)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "tool-call-and-end-call", "0003-tool-calls.json")))!;
        body["message"]!["toolCallList"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id,
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = JsonNode.Parse(c.ArgumentsJson) },
        })]);
        return body;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(JsonNode body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, response.StatusCode == HttpStatusCode.OK ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    /// <summary>The API with DynamoDB pointed at a closed local port: every storage call is refused.</summary>
    public sealed class Host : IDisposable
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private readonly WebApplicationFactory<Program> _app;

        public Host()
        {
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:PublicBaseUrl", "https://example-tunnel.trycloudflare.com");
                web.UseSetting("Vapi:ToolBudgetMilliseconds", BudgetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                web.UseSetting("Vapi:AssistantBudgetMilliseconds", BudgetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                web.UseSetting("DynamoDb:ServiceUrl", "http://127.0.0.1:9");
            });
            Client = _app.CreateClient();
        }

        public HttpClient Client { get; }

        public void Dispose()
        {
            Client.Dispose();
            _app.Dispose();
            _root.Dispose();
        }
    }
}
