using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Conversations;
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
/// Task 6.6, voice-agent-integration spec "Tenant is resolved from the dialled number", through the real API on a
/// DynamoDB Local test table. Bodies are the real (sanitised) payloads from <c>Fixtures/vapi/</c>, with the number's
/// Vapi id and the call id swapped for the test's own.
/// </summary>
public sealed class VapiTenantRoutingTests(VapiTenantRoutingTests.Host host) : IClassFixture<VapiTenantRoutingTests.Host>
{
    private const string Secret = "routing-test-secret-3c9d";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string FixtureCaller = "+15555550123";
    private const string PublicBaseUrl = "https://example-tunnel.trycloudflare.com";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- spec: "Unknown phone number on assistant request" ---

    [Fact]
    public async Task Assistant_request_for_an_unknown_number_gets_a_spoken_error_and_stores_nothing()
    {
        var (numberId, callId) = (Guid.NewGuid().ToString(), NewCallId());

        var response = await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, callId));

        Assert.Equal(VapiAssistantRequestHandler.UnknownNumberMessage, response.GetProperty("error").GetString());
        Assert.False(response.TryGetProperty("assistant", out _));
        Assert.Null(await ClaimedTenantAsync(callId));
    }

    [Fact]
    public async Task The_unknown_number_warning_names_the_number_id_and_call_but_never_the_caller()
    {
        var (numberId, callId) = (Guid.NewGuid().ToString(), NewCallId());

        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, callId));

        var warning = Assert.Single(host.Logs.Messages, m => m.Contains(numberId, StringComparison.Ordinal));
        Assert.Contains("unknown or inactive phone number id", warning, StringComparison.Ordinal);
        Assert.Contains(callId, warning, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains("5555550123", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_deactivated_number_is_treated_as_unknown()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        Assert.True(await NumberStore(tenantId).DeactivateAsync(VapiTenantResolver.Provider, numberId, Ct));
        var callId = NewCallId();

        var response = await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, callId));

        Assert.Equal(VapiAssistantRequestHandler.UnknownNumberMessage, response.GetProperty("error").GetString());
        Assert.Null(await ClaimedTenantAsync(callId));
    }

    [Fact]
    public async Task A_message_without_a_phone_number_id_is_treated_as_unknown()
    {
        var callId = NewCallId();
        var body = JsonNode.Parse(Fixture("tool-call-and-end-call/0001-assistant-request.json", FixtureNumberId, callId))!;
        body["message"]!["call"]!.AsObject().Remove("phoneNumberId");
        body["message"]!.AsObject().Remove("phoneNumber");

        var response = await PostAsync(body.ToJsonString());

        Assert.Equal(VapiAssistantRequestHandler.UnknownNumberMessage, response.GetProperty("error").GetString());
        Assert.Null(await ClaimedTenantAsync(callId));
    }

    // --- spec: "Unknown phone number on tool call" ---

    [Fact]
    public async Task Every_tool_call_for_an_unknown_number_gets_an_error_result()
    {
        var callId = NewCallId();
        var body = WithToolCalls(Fixture("tool-call-and-end-call/0003-tool-calls.json", Guid.NewGuid().ToString(), callId), ("tc1", "{}"), ("tc2", "{}"));

        var results = (await PostAsync(body)).GetProperty("results").EnumerateArray().ToList();

        Assert.Equal(["tc1", "tc2"], results.Select(r => r.GetProperty("toolCallId").GetString()));
        Assert.All(results, r => Assert.Equal(VapiToolCallsHandler.UnknownNumberError, r.GetProperty("error").GetString()));
        Assert.All(results, r => Assert.False(r.TryGetProperty("result", out _)));
        Assert.Null(await ClaimedTenantAsync(callId));
    }

    [Fact]
    public async Task An_end_of_call_report_for_an_unknown_number_is_acknowledged_and_not_stored()
    {
        var callId = NewCallId();

        var response = await PostAsync(Fixture("tool-call-and-end-call/0005-end-of-call-report.json", Guid.NewGuid().ToString(), callId));

        Assert.Empty(response.EnumerateObject());
        Assert.Null(await ClaimedTenantAsync(callId));
    }

    // --- spec: tool arguments never choose the tenant ---

    [Fact]
    public async Task A_tenant_id_in_tool_arguments_is_ignored()
    {
        var (tenantA, numberA) = await TenantWithNumberAsync();
        var (tenantB, _) = await TenantWithNumberAsync();
        var callId = NewCallId();
        var arguments = JsonSerializer.Serialize(new { tenantId = tenantB, tenant_id = tenantB, tenant = tenantB, note = "hello" });
        var body = WithToolCalls(Fixture("tool-call-and-end-call/0003-tool-calls.json", numberA, callId), ("tc1", arguments));

        await PostAsync(body);

        Assert.Equal(tenantA, await ClaimedTenantAsync(callId));
    }

    // --- task 7.1: the tenant's assistant ---

    [Fact]
    public async Task A_known_number_with_a_profile_gets_its_assistant_within_a_second_when_warm()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var context = Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
            "Main Street Plumbing", "America/Chicago", [new BusinessHours(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(17, 0))],
            "Springfield", ["62701"], "Thanks for calling Main Street Plumbing. How can I help?", "", "", ["plumbing"]), Ct);
        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, NewCallId())); // warm-up

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var response = await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, NewCallId()));
        timer.Stop();

        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1), $"Answered in {timer.Elapsed.TotalMilliseconds:F0} ms.");
        var assistant = response.GetProperty("assistant");
        Assert.StartsWith("Hi, you've reached the AI assistant for Main Street Plumbing.", assistant.GetProperty("firstMessage").GetString(), StringComparison.Ordinal);
        Assert.Contains("You are the phone assistant for Main Street Plumbing", assistant.GetProperty("model").GetProperty("messages")[0].GetProperty("content").GetString(), StringComparison.Ordinal);
        var server = assistant.GetProperty("model").GetProperty("tools")[0].GetProperty("server");
        Assert.Equal(PublicBaseUrl + VapiWebhookEndpoint.Path, server.GetProperty("url").GetString());
        Assert.Equal(Secret, server.GetProperty("headers").GetProperty(VapiWebhookOptions.SecretHeaderName).GetString());
        Assert.False(assistant.GetProperty("artifactPlan").GetProperty("recordingEnabled").GetBoolean());
    }

    // --- business-types task 2.1: the type's pack builds the assistant ---

    [Fact]
    public async Task A_home_services_call_gets_exactly_the_five_tools_and_hang_up()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var context = Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
            "Main Street Plumbing", "America/Chicago", [new BusinessHours(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(17, 0))],
            "Springfield", ["62701"], "Thanks for calling.", "", "", ["plumbing"]), Ct);

        var response = await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, NewCallId()));

        var tools = response.GetProperty("assistant").GetProperty("model").GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(
            ["intake_update", "check_availability", "book_appointment", "capture_lead", "transfer_to_person"],
            tools.Where(t => t.TryGetProperty("function", out _)).Select(t => t.GetProperty("function").GetProperty("name").GetString()));
        Assert.Equal("endCall", tools[^1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_restaurant_without_a_menu_gets_an_assistant_that_takes_no_orders()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var context = Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
            "Luigi's Pizza", "America/Chicago", [new BusinessHours(DayOfWeek.Monday, new TimeOnly(11, 0), new TimeOnly(22, 0))],
            "", [], "Thanks for calling Luigi's.", "", "", []) { BusinessType = BusinessType.Restaurant }, Ct);

        var response = await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, NewCallId()));

        // phone-ordering task 4.1 (design P2): the hours and a transfer, never an order.
        var model = response.GetProperty("assistant").GetProperty("model");
        Assert.Equal(["transfer_to_person", "request_callback", "order_status"], model.GetProperty("tools").EnumerateArray()
            .Where(t => t.GetProperty("type").GetString() == "function").Select(t => t.GetProperty("function").GetProperty("name").GetString()));
        var prompt = model.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("The restaurant is not taking orders by phone right now.", prompt, StringComparison.Ordinal);
        Assert.Contains("Monday 11:00-22:00", prompt, StringComparison.Ordinal);
    }

    // --- business-types task 2.2: a tool outside the business's type is refused ---

    [Fact]
    public async Task A_tool_outside_the_type_does_not_run()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var context = Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
            "Luigi's Pizza", "America/Chicago", [new BusinessHours(DayOfWeek.Monday, new TimeOnly(11, 0), new TimeOnly(22, 0))],
            "", [], "Thanks for calling Luigi's.", "", "", []) { BusinessType = BusinessType.Restaurant }, Ct);
        var callId = NewCallId();
        // As on a real call: the assistant is requested first, which records the type.
        await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, callId));
        var node = JsonNode.Parse(Fixture("tool-call-and-end-call/0003-tool-calls.json", numberId, callId))!;
        node["message"]!["toolCallList"] = new JsonArray(
            new JsonObject { ["id"] = "tc-book", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "book_appointment", ["arguments"] = new JsonObject { ["slotId"] = "s1", ["name"] = "Pat Caller" } } },
            new JsonObject { ["id"] = "tc-intake", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "intake_update", ["arguments"] = new JsonObject { ["statement"] = "my sink leaks" } } });

        var response = await PostAsync(node.ToJsonString());

        var results = response.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(
            [("tc-book", VapiToolDispatcher.NotOfferedError), ("tc-intake", VapiToolDispatcher.NotOfferedError)],
            results.Select(r => (r.GetProperty("toolCallId").GetString(), r.GetProperty("error").GetString())));
        Assert.Contains(host.Logs.Messages, m => m == $"Tool book_appointment refused on call {callId}: not offered for business type Restaurant.");
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains("Pat Caller", StringComparison.Ordinal) || m.Contains("my sink leaks", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Messages, m => m.StartsWith("Tool book_appointment on call " + callId + ": ok", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_call_from_before_types_runs_its_tools_as_before()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var context = Context(tenantId);
        await new DynamoBusinessProfileStore(new TenantScopedTable(host.Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
            "Main Street Plumbing", "America/Chicago", [new BusinessHours(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(17, 0))],
            "Springfield", ["62701"], "Thanks for calling.", "", "", ["plumbing"]), Ct);

        // No assistant request: the conversation has no type, as for calls made before this change.
        var response = await PostAsync(WithToolCalls(Fixture("tool-call-and-end-call/0003-tool-calls.json", numberId, NewCallId()), ("tc1", """{ "statement": "my sink leaks" }""")));

        Assert.False(response.GetProperty("results")[0].TryGetProperty("error", out _));
    }

    [Fact]
    public void Every_production_tool_belongs_to_a_business_type()
    {
        using var scope = host.Services.CreateScope();
        var packs = scope.ServiceProvider.GetRequiredService<BusinessTypePacks>();

        var tools = scope.ServiceProvider.GetServices<IVapiTool>().Select(t => t.Name).ToList();

        Assert.NotEmpty(tools);
        Assert.All(tools, name => Assert.True(packs.OfferedByAny(name), $"Tool {name} is offered by no business type."));
    }

    // --- AP9: one conversation per call, created by whichever message arrives first ---

    [Fact]
    public async Task A_whole_call_for_a_known_number_creates_one_conversation_for_its_tenant_and_stores_the_report()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var callId = NewCallId();

        var assistant = await PostAsync(Fixture("tool-call-and-end-call/0001-assistant-request.json", numberId, callId));
        var claimAfterAssistant = await ClaimAsync(callId);
        var tools = await PostAsync(Fixture("tool-call-and-end-call/0003-tool-calls.json", numberId, callId));
        var report = await PostAsync(Fixture("tool-call-and-end-call/0005-end-of-call-report.json", numberId, callId));
        await PostAsync(Fixture("tool-call-and-end-call/0005-end-of-call-report.json", numberId, callId)); // a duplicate report

        // This tenant has no business profile, so the call is declined politely, but the conversation already exists.
        Assert.Equal(VapiAssistantRequestHandler.NotReadyMessage, assistant.GetProperty("error").GetString());
        Assert.Equal(tenantId, claimAfterAssistant?.TenantId);

        // The recorded call used capture mode's test tool, which no longer exists: one error for its one call id.
        var result = Assert.Single(tools.GetProperty("results").EnumerateArray());
        Assert.Equal(Api.Webhooks.Tools.VapiToolDispatcher.UnknownToolError, result.GetProperty("error").GetString());
        Assert.Empty(report.EnumerateObject());

        // One conversation, the one claimed first, now holding the report.
        Assert.Equal(claimAfterAssistant, await ClaimAsync(callId));
        var store = ConversationStore(tenantId);
        var conversation = await store.GetAsync(claimAfterAssistant!.Value.ConversationId, Ct);
        Assert.NotNull(conversation);
        Assert.Equal(callId, conversation.ProviderCallId);
        Assert.Equal(FixtureCaller, conversation.CallerNumber);
        Assert.Equal("assistant-ended-call", conversation.EndedReason);
        Assert.Equal(DateTimeOffset.Parse("2026-10-30T18:08:37.190Z", System.Globalization.CultureInfo.InvariantCulture), conversation.StartedAtUtc);
        Assert.NotEmpty(await store.GetTranscriptAsync(conversation.Id, Ct));
        Assert.Single((await store.ListAsync(25, null, Ct)).Items);
    }

    [Fact]
    public async Task A_report_arriving_first_still_creates_the_conversation()
    {
        var (tenantId, numberId) = await TenantWithNumberAsync();
        var callId = NewCallId();

        await PostAsync(Fixture("default-server-messages/0028-end-of-call-report.json", numberId, callId));

        var claim = await ClaimAsync(callId);
        Assert.Equal(tenantId, claim?.TenantId);
        Assert.Equal("customer-ended-call", (await ConversationStore(tenantId).GetAsync(claim!.Value.ConversationId, Ct))?.EndedReason);
    }

    [Theory]
    [InlineData("tool-call-and-end-call/0001-assistant-request.json")]
    [InlineData("tool-call-and-end-call/0003-tool-calls.json")]
    [InlineData("tool-call-and-end-call/0005-end-of-call-report.json")]
    public async Task An_unusable_call_id_is_answered_without_storing_anything(string fixture)
    {
        var (_, numberId) = await TenantWithNumberAsync();
        var callId = "call#" + Guid.NewGuid().ToString("N");

        using var response = await host.Client.SendAsync(Post(Fixture(fixture, numberId, callId)), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(await ClaimedTenantAsync(callId));
    }

    // --- helpers ---

    private static string NewCallId() => Guid.NewGuid().ToString();

    /// <summary>A fixture body for the given number and call (the fixtures all share one sanitised call id per call).</summary>
    private static string Fixture(string name, string numberId, string callId)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, name)))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        return body.ToJsonString().Replace(FixtureNumberId, numberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal);
    }

    private static string WithToolCalls(string body, params (string Id, string ArgumentsJson)[] calls)
    {
        var node = JsonNode.Parse(body)!;
        node["message"]!["toolCallList"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id,
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = "intake_update", ["arguments"] = JsonNode.Parse(c.ArgumentsJson) },
        })]);
        return node.ToJsonString();
    }

    private async Task<JsonElement> PostAsync(string body)
    {
        using var response = await host.Client.SendAsync(Post(body), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    private static HttpRequestMessage Post(string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        return request;
    }

    private async Task<(string TenantId, string NumberId)> TenantWithNumberAsync()
    {
        var tenantId = $"tenant-{Guid.NewGuid():N}";
        var numberId = Guid.NewGuid().ToString();
        var e164 = "+1217" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await NumberStore(tenantId).AssignAsync(new PhoneNumberAssignment(e164, VapiTenantResolver.Provider, numberId), Ct);
        return (tenantId, numberId);
    }

    private DynamoPhoneNumberStore NumberStore(string tenantId) => new(new PlatformTable(host.Table.Client, Options), Context(tenantId));

    private DynamoConversationStore ConversationStore(string tenantId)
    {
        var context = Context(tenantId);
        return new DynamoConversationStore(new TenantScopedTable(host.Table.Client, context, Options), new PlatformTable(host.Table.Client, Options), new TenantKeys(context), context);
    }

    private static Application.Tenancy.TenantContext Context(string tenantId)
    {
        var context = new Application.Tenancy.TenantContext();
        context.Set(tenantId);
        return context;
    }

    private IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = host.Table.TableName });

    /// <summary>The platform claim for a call (AP9): which tenant and conversation it belongs to, or null if never claimed.</summary>
    private async Task<(string TenantId, string ConversationId)?> ClaimAsync(string callId)
    {
        var item = (await host.Table.Client.GetItemAsync(new GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + callId }, [DispatchTable.SortKey] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        return item is { Count: > 0 } ? (item["TenantId"].S, item["ConversationId"].S) : null;
    }

    private async Task<string?> ClaimedTenantAsync(string callId) => (await ClaimAsync(callId))?.TenantId;

    /// <summary>One API host on one test table for the whole class (one host per test case would exhaust inotify instances).</summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        /// <summary>The app's services (business-types: the registered tools and packs).</summary>
        public IServiceProvider Services => _app!.Services;

        public DynamoDbTableFixture Table { get; } = new();

        public VapiWebhookTests.LogCapture Logs { get; } = new();

        public HttpClient Client { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:PublicBaseUrl", PublicBaseUrl + "/");
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs));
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
