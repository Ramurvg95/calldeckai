using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Api.Webhooks;
using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>
/// Task 7.2, voice-agent-integration spec "Tool-call responses follow the platform contract", through the real API on
/// a DynamoDB Local test table, with test tools registered next to the real dispatcher and a 300 ms tool budget.
/// </summary>
public sealed class VapiToolDispatcherTests(VapiToolDispatcherTests.Host host) : IClassFixture<VapiToolDispatcherTests.Host>
{
    private const string Secret = "dispatcher-test-secret-9b2f";
    private const int BudgetMilliseconds = 300;
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- spec: "Two tool calls in one message" ---

    [Fact]
    public async Task Two_tool_calls_get_two_results_in_order_with_their_ids()
    {
        var results = await CallAsync(("tc1", "echo_tool", """{ "note": "one" }"""), ("tc2", "echo_tool", """{ "note": "two" }"""));

        Assert.Equal(["tc1", "tc2"], results.Select(r => r.GetProperty("toolCallId").GetString()));
        Assert.Equal(["echo tc1 one", "echo tc2 two"], results.Select(r => r.GetProperty("result").GetString()));
    }

    // --- spec: "Unknown tool name" ---

    [Fact]
    public async Task An_unknown_tool_gets_an_error_entry_with_http_200()
    {
        var result = Assert.Single(await CallAsync(("tc1", "delete_everything", "{}")));

        Assert.Equal(VapiToolDispatcher.UnknownToolError, result.GetProperty("error").GetString());
        Assert.False(result.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task A_planned_tool_that_is_not_registered_yet_says_so()
    {
        var result = Assert.Single(await CallAsync(("tc1", "check_availability", "{}")));

        Assert.Equal(VapiToolDispatcher.NotAvailableError, result.GetProperty("error").GetString());
    }

    // --- spec: "Invalid tool arguments" ---

    [Fact]
    public async Task Book_appointment_without_a_callback_number_gets_an_error_naming_the_field()
    {
        var result = Assert.Single(await CallAsync(withCallerId: false,
            ("tc1", "book_appointment", """{ "slotId": "s1", "name": "Pat Tester", "address": "1 Main Street, Springfield 62701" }""")));

        Assert.Contains("'phone'", result.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("ask for a callback number", result.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.False(result.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task Book_appointment_without_a_number_uses_the_caller_id()
    {
        var result = Assert.Single(await CallAsync(
            ("tc1", "book_appointment", """{ "slotId": "s1", "name": "Pat Tester", "address": "1 Main Street, Springfield 62701" }""")));

        Assert.Equal("parsed +15555550123 from caller id", result.GetProperty("result").GetString());
    }

    // --- result XOR error, failures and the time budget ---

    [Fact]
    public async Task Every_entry_has_exactly_one_of_result_or_error_and_one_failure_does_not_stop_the_others()
    {
        var results = await CallAsync(
            ("tc1", "fail_tool", "{}"), ("tc2", "echo_tool", """{ "note": "after" }"""), ("tc3", "refuse_tool", "{}"), ("tc4", "nope", "{}"));

        Assert.Equal(["tc1", "tc2", "tc3", "tc4"], results.Select(r => r.GetProperty("toolCallId").GetString()));
        Assert.All(results, r => Assert.True(r.TryGetProperty("result", out _) ^ r.TryGetProperty("error", out _)));
        Assert.Equal(FailingTool.FallbackText, results[0].GetProperty("error").GetString());
        Assert.Equal("echo tc2 after", results[1].GetProperty("result").GetString());
        Assert.Equal("refused", results[2].GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_failing_tool_is_logged_without_its_exception_message()
    {
        await CallAsync(("tc1", "fail_tool", "{}"));

        var logged = Assert.Single(host.Logs.Messages, m => m.Contains("Tool fail_tool failed", StringComparison.Ordinal));
        Assert.Contains("InvalidOperationException", logged, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains(FailingTool.SecretMessage, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("slow_tool")]
    [InlineData("stubborn_tool")]
    public async Task A_tool_over_its_budget_gets_its_fallback_in_time(string tool)
    {
        var timer = Stopwatch.StartNew();
        var results = await CallAsync(("tc1", tool, "{}"), ("tc2", "echo_tool", """{ "note": "next" }"""));
        timer.Stop();

        Assert.Equal(SlowTool.FallbackText, results[0].GetProperty("error").GetString());
        Assert.Equal("echo tc2 next", results[1].GetProperty("result").GetString());
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(BudgetMilliseconds * 4), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
        Assert.Contains(host.Logs.Messages, m => m.Contains($"Tool {tool} ran out of its {BudgetMilliseconds} ms budget", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tool_name_that_is_not_plain_text_is_not_logged()
    {
        await CallAsync(("tc1", "drop table; +15555550123", "{}"));

        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains("drop table", StringComparison.Ordinal));
        Assert.Contains(host.Logs.Messages, m => m.Contains("Unknown tool (not shown)", StringComparison.Ordinal));
    }

    // --- helpers ---

    private Task<List<JsonElement>> CallAsync(params (string Id, string Name, string ArgumentsJson)[] calls) => CallAsync(true, calls);

    private async Task<List<JsonElement>> CallAsync(bool withCallerId, params (string Id, string Name, string ArgumentsJson)[] calls)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "tool-call-and-end-call", "0003-tool-calls.json")))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        body = JsonNode.Parse(body.ToJsonString().Replace(FixtureNumberId, host.NumberId, StringComparison.Ordinal).Replace(fixtureCallId, Guid.NewGuid().ToString(), StringComparison.Ordinal))!;
        body["message"]!["toolCallList"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id,
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = JsonNode.Parse(c.ArgumentsJson) },
        })]);
        if (!withCallerId)
        {
            body["message"]!.AsObject().Remove("customer");
            body["message"]!["call"]!.AsObject().Remove("customer");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("results").Clone().EnumerateArray()];
    }

    private sealed class EchoTool : IVapiTool
    {
        public string Name => "echo_tool";

        public string Fallback => "echo failed";

        public Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken) =>
            Task.FromResult(ToolOutcome.Ok($"echo {context.ToolCallId} {arguments.GetProperty("note").GetString()}"));
    }

    private sealed class RefuseTool : IVapiTool
    {
        public string Name => "refuse_tool";

        public string Fallback => "refuse failed";

        public Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken) =>
            Task.FromResult(ToolOutcome.Fail("refused"));
    }

    private sealed class FailingTool : IVapiTool
    {
        public const string FallbackText = "Something went wrong. Apologise and offer a callback.";
        public const string SecretMessage = "caller said 1 Main Street";

        public string Name => "fail_tool";

        public string Fallback => FallbackText;

        public Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(SecretMessage);
    }

    /// <summary>Honours its cancellation token.</summary>
    private sealed class SlowTool : IVapiTool
    {
        public const string FallbackText = "That took too long. Apologise and offer a callback.";

        public string Name => "slow_tool";

        public string Fallback => FallbackText;

        public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            return ToolOutcome.Ok("too late");
        }
    }

    /// <summary>Ignores its cancellation token: the dispatcher must stop waiting anyway.</summary>
    private sealed class StubbornTool : IVapiTool
    {
        public string Name => "stubborn_tool";

        public string Fallback => SlowTool.FallbackText;

        public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None);
            return ToolOutcome.Ok("too late");
        }
    }

    /// <summary>The real book_appointment argument parser in front of a stub (the booking itself is task 7.4).</summary>
    private sealed class BookingArgumentsTool : IVapiTool
    {
        public string Name => "book_appointment";

        public string Fallback => "booking failed";

        public Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
        {
            var parsed = ToolArguments.BookAppointment(arguments, context.CallerNumber);
            return Task.FromResult(parsed.Value is { } booking
                ? ToolOutcome.Ok($"parsed {booking.Phone}{(booking.PhoneFromCallerId ? " from caller id" : "")}")
                : ToolOutcome.Fail(parsed.Error!));
        }
    }

    /// <summary>One API host, test table and phone number for the whole class.</summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public HttpClient Client { get; private set; } = null!;

        public string NumberId { get; } = Guid.NewGuid().ToString();

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            var context = new TenantContext();
            context.Set($"tenant-{Guid.NewGuid():N}");
            var options = Options.Create(new DynamoDbOptions { TableName = Table.TableName });
            var e164 = "+1309" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await new DynamoPhoneNumberStore(new PlatformTable(Table.Client, options), context)
                .AssignAsync(new PhoneNumberAssignment(e164, VapiTenantResolver.Provider, NumberId), TestContext.Current.CancellationToken);

            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:ToolBudgetMilliseconds", BudgetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs));
                web.ConfigureServices(services =>
                {
                    services.AddScoped<IVapiTool, EchoTool>();
                    services.AddScoped<IVapiTool, RefuseTool>();
                    services.AddScoped<IVapiTool, FailingTool>();
                    services.AddScoped<IVapiTool, SlowTool>();
                    services.AddScoped<IVapiTool, StubbornTool>();
                    services.AddScoped<IVapiTool, BookingArgumentsTool>();
                });
            });
            Client = _app.CreateClient();
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }

            await _root.DisposeAsync();
            await Table.DisposeAsync();
        }
    }
}
