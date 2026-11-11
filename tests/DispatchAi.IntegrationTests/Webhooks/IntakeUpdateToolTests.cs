using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Intake;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>
/// Task 7.3, voice-agent-integration spec "Intake tool drives the conversation" and call-safety "escalation does not
/// depend on storage", through the real API on a DynamoDB Local test table. The demo tenant offers plumbing only.
/// </summary>
public sealed class IntakeUpdateToolTests(IntakeUpdateToolTests.Host host) : IClassFixture<IntakeUpdateToolTests.Host>
{
    private const string Secret = "intake-tool-test-secret-41de";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- spec: "Intake update returns the next question" ---

    [Fact]
    public async Task Intake_update_returns_the_next_question()
    {
        var callId = NewCallId();

        var result = await IntakeAsync(host.Normal, callId, """{ "statement": "I have a leak somewhere" }""");

        Assert.Equal("ask", result.GetProperty("action").GetString());
        Assert.Equal("active_leak", result.GetProperty("category").GetString());
        Assert.Equal("leak_location", result.GetProperty("questionId").GetString());
        Assert.Equal("Where is the water coming from?", result.GetProperty("text").GetString());
        Assert.Equal("choice", result.GetProperty("answerType").GetString());
        Assert.Contains("ceiling", result.GetProperty("options").EnumerateArray().Select(o => o.GetString()));
        Assert.DoesNotContain(result.GetProperty("pending").EnumerateArray(), p => p.GetProperty("id").GetString() == "leak_location");
        Assert.Equal("active_leak", (await SessionAsync(callId))!.CategoryId);
    }

    [Fact]
    public async Task Answers_are_kept_between_turns_and_never_asked_again()
    {
        var callId = NewCallId();
        await IntakeAsync(host.Normal, callId, """{ "statement": "my ceiling is leaking" }""");

        var result = await IntakeAsync(host.Normal, callId, """
            { "statement": "from the ceiling, and yes it's still dripping",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": "true" } ] }
            """);

        Assert.Equal("near_electrical", result.GetProperty("questionId").GetString());
        var session = (await SessionAsync(callId))!;
        Assert.Equal(["leak_location", "water_flowing_now"], session.Answers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Domain.Workflows.AnswerValue.Of(true), session.Answers["water_flowing_now"].Value);
    }

    [Fact]
    public async Task A_choice_question_tells_the_assistant_which_option_ids_to_submit()
    {
        var result = await IntakeAsync(host.Normal, NewCallId(), """{ "statement": "I have a leak somewhere" }""");

        var say = result.GetProperty("say").GetString()!;
        Assert.Contains("Ask this question as written", say, StringComparison.Ordinal);
        Assert.All(result.GetProperty("options").EnumerateArray(), o => Assert.Contains(o.GetString()!, say, StringComparison.Ordinal));
    }

    // Found on a real test call: the model recorded "The gate code is 1234" when the caller had only said "Yeah".
    [Fact]
    public async Task A_text_answer_the_caller_did_not_give_is_rejected_and_asked_for()
    {
        var callId = NewCallId();
        await LeakUntilStartedWhenAsync(callId);

        var result = await IntakeAsync(host.Normal, callId, """{ "statement": "Yeah.", "answers": [ { "questionId": "started_when", "value": "The leak started 1234 days ago" } ] }""");

        Assert.Equal("started_when", result.GetProperty("questionId").GetString());
        var rejected = Assert.Single(result.GetProperty("rejected").EnumerateArray());
        Assert.Equal(("started_when", Api.Webhooks.Tools.AnswerGrounding.Reason), (rejected.GetProperty("questionId").GetString(), rejected.GetProperty("reason").GetString()));
        Assert.False((await SessionAsync(callId))!.Answers.ContainsKey("started_when"));
    }

    [Fact]
    public async Task A_text_answer_in_the_callers_words_is_recorded()
    {
        var callId = NewCallId();
        await LeakUntilStartedWhenAsync(callId);

        var result = await IntakeAsync(host.Normal, callId, """{ "statement": "About an hour ago.", "answers": [ { "questionId": "started_when", "value": "about an hour ago" } ] }""");

        Assert.Equal("complete", result.GetProperty("action").GetString());
        Assert.False(result.TryGetProperty("rejected", out _));
        Assert.Equal(Domain.Workflows.AnswerValue.Of("about an hour ago"), (await SessionAsync(callId))!.Answers["started_when"].Value);
    }

    private async Task LeakUntilStartedWhenAsync(string callId)
    {
        await IntakeAsync(host.Normal, callId, """{ "statement": "my ceiling is leaking" }""");
        var next = await IntakeAsync(host.Normal, callId, """
            { "statement": "from the ceiling, it's flowing, not near anything electrical",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": true }, { "questionId": "near_electrical", "value": false } ] }
            """);
        Assert.Equal("started_when", next.GetProperty("questionId").GetString());
    }

    [Fact]
    public async Task A_service_the_tenant_does_not_offer_is_not_offered()
    {
        var result = await IntakeAsync(host.Normal, NewCallId(), """{ "statement": "my air conditioner is not cooling at all" }""");

        Assert.Equal("not_offered", result.GetProperty("action").GetString());
        Assert.False(result.TryGetProperty("questionId", out _));
    }

    [Fact]
    public async Task Invalid_arguments_are_an_error_not_a_turn()
    {
        var callId = NewCallId();

        var entry = await CallAsync(host.Normal, callId, "{}");

        Assert.Contains("'statement' is required", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Null(await SessionAsync(callId));
    }

    // --- spec: "Intake update returns safety escalation" ---

    [Fact]
    public async Task Intake_update_returns_safety_escalation()
    {
        var callId = NewCallId();

        var result = await IntakeAsync(host.Normal, callId, """{ "statement": "the outlet is sparking and smoking" }""");

        Assert.Equal("safety", result.GetProperty("action").GetString());
        Assert.Contains(result.GetProperty("script").GetString(), host.SafetyScripts);
        Assert.True(result.GetProperty("endCall").GetBoolean());
        Assert.False(result.TryGetProperty("questionId", out _));
        Assert.True((await SessionAsync(callId))!.IsEscalated);

        // Escalation is final for the call.
        var again = await IntakeAsync(host.Normal, callId, """{ "statement": "ok, but can someone still come tomorrow?" }""");
        Assert.Equal(("safety", result.GetProperty("script").GetString()), (again.GetProperty("action").GetString(), again.GetProperty("script").GetString()));
    }

    [Fact]
    public async Task A_safety_answer_escalates_too()
    {
        var callId = NewCallId();
        await IntakeAsync(host.Normal, callId, """{ "statement": "my ceiling is leaking" }""");

        var result = await IntakeAsync(host.Normal, callId, """
            { "statement": "yes it's flowing and it's running into the outlets",
              "answers": [ { "questionId": "water_flowing_now", "value": true }, { "questionId": "near_electrical", "value": "true" } ] }
            """);

        Assert.Equal("safety", result.GetProperty("action").GetString());
    }

    // --- spec: "Storage unavailable during a safety trigger" ---

    [Theory]
    [InlineData(StorageFault.Throws)]
    [InlineData(StorageFault.Hangs)]
    public async Task Storage_unavailable_during_a_safety_trigger_still_escalates(StorageFault fault)
    {
        var timer = Stopwatch.StartNew();

        var result = await IntakeAsync(host.Broken(fault), NewCallId(), """{ "statement": "there are sparks coming out of my bedroom outlet" }""");
        timer.Stop();

        Assert.Equal("safety", result.GetProperty("action").GetString());
        Assert.Contains(result.GetProperty("script").GetString(), host.SafetyScripts);
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(Host.BrokenBudgetMilliseconds), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
        Assert.Contains(host.Logs.Messages, m => m.Contains("returned without saving the session", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(StorageFault.Throws)]
    [InlineData(StorageFault.Hangs)]
    public async Task Storage_unavailable_without_danger_gets_the_fallback_that_still_mentions_911(StorageFault fault)
    {
        var entry = await CallAsync(host.Broken(fault), NewCallId(), """{ "statement": "my kitchen drain is clogged" }""");

        Assert.Contains("call 911", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("capture_lead", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    // --- helpers ---

    public enum StorageFault
    {
        Throws,
        Hangs,
    }

    private static string NewCallId() => Guid.NewGuid().ToString();

    // call-flow-fixes task 2.1, spec "Open question guidance".
    [Fact]
    public async Task An_open_question_says_that_a_no_is_complete_and_must_not_be_confirmed()
    {
        var callId = NewCallId();
        await IntakeAsync(host.Normal, callId, """{ "statement": "water is leaking from the ceiling" }""");

        var result = await IntakeAsync(host.Normal, callId, """
            { "statement": "from the ceiling, yes it is flowing, nothing electrical near it",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": true },
                           { "questionId": "near_electrical", "value": false } ] }
            """);

        Assert.Equal(("started_when", "text"), (result.GetProperty("questionId").GetString(), result.GetProperty("answerType").GetString()));
        Assert.Contains("If they say no, none or nothing, that is a complete answer", result.GetProperty("say").GetString(), StringComparison.Ordinal);
        Assert.Contains("do not ask them to confirm it", result.GetProperty("say").GetString(), StringComparison.Ordinal);
    }

    private async Task<JsonElement> IntakeAsync(HttpClient client, string callId, string arguments)
    {
        var entry = await CallAsync(client, callId, arguments);
        Assert.False(entry.TryGetProperty("error", out var error), error.ToString());
        return JsonDocument.Parse(entry.GetProperty("result").GetString()!).RootElement.Clone();
    }

    private async Task<JsonElement> CallAsync(HttpClient client, string callId, string arguments)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "tool-call-and-end-call", "0003-tool-calls.json")))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        body = JsonNode.Parse(body.ToJsonString().Replace(FixtureNumberId, host.NumberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
        body["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = "tc-" + Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = "intake_update", ["arguments"] = JsonNode.Parse(arguments) },
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("results")[0].Clone();
    }

    /// <summary>The call's stored intake session, found through the call's conversation claim (AP9).</summary>
    private async Task<IntakeState?> SessionAsync(string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + callId }, [DispatchTable.SortKey] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        Assert.Equal(host.TenantId, claim["TenantId"].S);
        var context = new TenantContext();
        context.Set(host.TenantId);
        var store = new DynamoIntakeSessionStore(new TenantScopedTable(host.Table.Client, context, host.Options), new TenantKeys(context), TimeProvider.System);
        return (await store.GetAsync(claim["ConversationId"].S, Ct))?.State;
    }

    /// <summary>A session store that fails every call, either at once or by never answering.</summary>
    private sealed class BrokenSessionStore(StorageFault fault) : IIntakeSessionStore
    {
        public Task<StoredIntakeSession?> GetAsync(string conversationId, CancellationToken cancellationToken = default) => Fail<StoredIntakeSession?>(cancellationToken);

        public Task<bool> TrySaveAsync(string conversationId, IntakeState state, long expectedVersion, CancellationToken cancellationToken = default) => Fail<bool>(cancellationToken);

        private async Task<T> Fail<T>(CancellationToken cancellationToken)
        {
            if (fault == StorageFault.Hangs)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            throw new Amazon.DynamoDBv2.AmazonDynamoDBException("Simulated: the table is unreachable.");
        }
    }

    /// <summary>
    /// One test table with a plumbing-only tenant and its number, and three API hosts on it: normal storage, and a
    /// session store that throws or hangs (with a 1 s tool budget, so a hang is cut short).
    /// </summary>
    public sealed class Host : IAsyncLifetime
    {
        public const int BrokenBudgetMilliseconds = 1000;

        private readonly WebApplicationFactory<Program> _root = new();
        private readonly List<WebApplicationFactory<Program>> _apps = [];
        private readonly Dictionary<StorageFault, HttpClient> _broken = [];

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public string TenantId { get; } = $"tenant-{Guid.NewGuid():N}";

        public string NumberId { get; } = Guid.NewGuid().ToString();

        public HttpClient Normal { get; private set; } = null!;

        public IReadOnlyCollection<string> SafetyScripts { get; private set; } = [];

        public IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = Table.TableName });

        public HttpClient Broken(StorageFault fault) => _broken[fault];

        public async ValueTask InitializeAsync()
        {
            var ct = TestContext.Current.CancellationToken;
            await Table.InitializeAsync();
            var context = new TenantContext();
            context.Set(TenantId);
            var e164 = "+1618" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await new DynamoPhoneNumberStore(new PlatformTable(Table.Client, Options), context).AssignAsync(new PhoneNumberAssignment(e164, VapiTenantResolver.Provider, NumberId), ct);
            await new DynamoBusinessProfileStore(new TenantScopedTable(Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
                "Main Street Plumbing", "America/Chicago", [new BusinessHours(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(17, 0))],
                "Springfield", ["62701"], "Thanks for calling. I'm an AI assistant.", "", "", ["plumbing"]), ct);

            Normal = Start(null);
            _broken[StorageFault.Throws] = Start(StorageFault.Throws);
            _broken[StorageFault.Hangs] = Start(StorageFault.Hangs);
            SafetyScripts = [.. _apps[0].Services.GetRequiredService<SafetyRuleSet>().Scripts.Values];
        }

        private HttpClient Start(StorageFault? fault)
        {
            var app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs));
                if (fault is { } f)
                {
                    web.UseSetting("Vapi:ToolBudgetMilliseconds", BrokenBudgetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    web.ConfigureServices(services => services.AddScoped<IIntakeSessionStore>(_ => new BrokenSessionStore(f)));
                }
            });
            _apps.Add(app);
            return app.CreateClient();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var app in _apps)
            {
                await app.DisposeAsync();
            }

            await _root.DisposeAsync();
            await Table.DisposeAsync();
        }
    }
}
