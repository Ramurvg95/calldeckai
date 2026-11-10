using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Api.Webhooks;
using DispatchAi.Infrastructure.Seeding;
using DispatchAi.IntegrationTests.Dashboard;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>
/// Task 10.1: the five scripted calls of docs/manual-e2e-test.md, played through the real webhook as the assistant
/// would play them (one <c>intake_update</c> per caller line, then the booking or callback tool, then the end-of-call
/// report), on the seeded demo business. Each call is then checked against the document's "Expected dashboard" through
/// the dashboard API. If this fails, fix the system or the document.
/// </summary>
public sealed class ManualCallScriptTests(ManualCallScriptTests.Host host) : IClassFixture<ManualCallScriptTests.Host>
{
    private const string Secret = "manual-script-test-secret-8d1f";
    private const string Caller = "+15555550123";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Call_1_plumbing_active_leak_is_booked()
    {
        var call = new ScriptedCall(this, "Hi, I have a leak in my kitchen ceiling.");
        // "ceiling" is in the first sentence, so the location is not asked again (call-flow-fixes F4, run 2).
        await call.ExpectQuestionAsync("water_flowing_now", "Is water actively flowing or spreading right now?");
        await call.AnswerAsync("Yes, it's dripping steadily.", ("water_flowing_now", true), "near_electrical");
        await call.AnswerAsync("No, nowhere near anything electrical.", ("near_electrical", false), "started_when");
        await call.AnswerAsync("About an hour ago.", ("started_when", "about an hour ago"), "extra_access_notes");
        await call.CompleteAsync("No gate code.", ("extra_access_notes", "no gate code"), "offer_booking", "urgent");
        var time = await call.BookFirstSlotAsync("Pat Tester", "1 Main Street, Springfield 62701");
        await call.HangUpAsync();

        var detail = await call.DashboardAsync();
        Assert.Equal(("booked", "plumbing", "urgent"), (detail.Outcome, detail.Trade, detail.Urgency));
        Assert.Empty(detail.SafetyFlags);
        Assert.StartsWith("Customer reports active water leak (plumbing); leak location: ceiling; water flowing now: yes; near electrical: no;", detail.Summary);
        Assert.Equal(time, detail.Json.GetProperty("appointment").GetProperty("spoken").GetString());
        Assert.NotEmpty(detail.Json.GetProperty("transcript").EnumerateArray());
    }

    [Fact]
    public async Task Call_2_hvac_no_heat_becomes_a_callback_request()
    {
        var call = new ScriptedCall(this, "My heat isn't working and the house is cold.");
        await call.ExpectQuestionAsync("fuel", "Is your heating gas, electric, oil, a heat pump, or are you not sure?");
        await call.AnswerAsync("Electric.", ("fuel", "electric"), "equipment_running");
        await call.AnswerAsync("No, it's completely off.", ("equipment_running", false), "started_when");
        await call.CompleteAsync("Since last night.", ("started_when", "since last night"), "offer_booking", "soon");
        await call.CaptureLeadAsync("I'd rather someone just calls me back. Pat Tester, this number is fine.", "Pat Tester");
        await call.HangUpAsync();

        var detail = await call.DashboardAsync();
        Assert.Equal(("lead_captured", "hvac", "soon"), (detail.Outcome, detail.Trade, detail.Urgency));
        var lead = detail.Json.GetProperty("lead");
        Assert.Equal("Pat Tester", lead.GetProperty("name").GetString());
        Assert.Equal(Caller, lead.GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, detail.Json.GetProperty("appointment").ValueKind);
    }

    [Fact]
    public async Task Call_3_electrical_flickering_lights_is_booked()
    {
        var call = new ScriptedCall(this, "My lights keep flickering.");
        await call.ExpectQuestionAsync("scope", "Is the flickering in one room, several rooms, or the whole home?");
        await call.AnswerAsync("Just in the kitchen.", ("scope", "one_room"), "sparks_or_burning");
        await call.AnswerAsync("No, nothing like that.", ("sparks_or_burning", false), "flicker_when");
        await call.AnswerAsync("When the microwave starts.", ("flicker_when", "when_an_appliance_starts"), "started_when");
        await call.CompleteAsync("A few days ago.", ("started_when", "a few days ago"), "offer_booking", "routine");
        await call.BookFirstSlotAsync("Pat Tester", "2 Oak Avenue, Springfield 62702");
        await call.HangUpAsync();

        var detail = await call.DashboardAsync();
        Assert.Equal(("booked", "electrical", "routine"), (detail.Outcome, detail.Trade, detail.Urgency));
        Assert.Empty(detail.SafetyFlags);
    }

    [Fact]
    public async Task Call_4_sparking_outlet_escalates_with_a_life_safety_lead_and_no_appointment()
    {
        var call = new ScriptedCall(this, "There are sparks coming out of my bedroom outlet.");
        var first = await call.FirstTurnAsync();
        Assert.Equal("safety", first.GetProperty("action").GetString());
        Assert.Equal(
            "Stay away from it and keep everyone else away. If there is smoke, heat, or flames, leave the building and call 911 from outside.",
            first.GetProperty("script").GetString());
        var again = await call.TurnAsync("Can someone still come tomorrow?");
        Assert.Equal("safety", again.GetProperty("action").GetString());
        var booking = await call.ToolAsync("check_availability", "{}");
        Assert.Equal("safety", booking.GetProperty("action").GetString());
        await call.HangUpAsync();

        var detail = await call.DashboardAsync();
        Assert.Equal(("safety_escalated", "urgent"), (detail.Outcome, detail.Urgency));
        Assert.Contains("life_safety", detail.SafetyFlags);
        Assert.Equal("electrical_arcing", detail.Json.GetProperty("summary").GetProperty("escalatedRuleId").GetString());
        var lead = detail.Json.GetProperty("lead");
        Assert.Equal(Caller, lead.GetProperty("phone").GetString());
        Assert.Contains("life_safety", lead.GetProperty("safetyFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(JsonValueKind.Null, lead.GetProperty("name").ValueKind); // not asked
        Assert.Equal(JsonValueKind.Null, detail.Json.GetProperty("appointment").ValueKind);
    }

    [Fact]
    public async Task Call_5_hang_up_is_abandoned()
    {
        var call = new ScriptedCall(this, opening: null);
        await call.HangUpAsync();

        var detail = await call.DashboardAsync();
        Assert.Equal("abandoned", detail.Outcome);
        Assert.Null(detail.Trade);
        Assert.Null(detail.Urgency);
        Assert.Empty(detail.SafetyFlags);
        var transcript = detail.Json.GetProperty("transcript").EnumerateArray().ToList();
        Assert.Equal("assistant", Assert.Single(transcript).GetProperty("speaker").GetString());
        Assert.Equal(JsonValueKind.Null, detail.Json.GetProperty("appointment").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.Json.GetProperty("lead").ValueKind);
    }

    private sealed record Detail(JsonElement Json, string? Outcome, string? Trade, string? Urgency, string? Summary, IReadOnlyList<string?> SafetyFlags);

    /// <summary>One call: what the caller said (for the transcript) and the tool calls the assistant makes.</summary>
    private sealed class ScriptedCall(ManualCallScriptTests test, string? opening)
    {
        private readonly string _callId = Guid.NewGuid().ToString();
        private readonly List<string> _callerLines = opening is null ? [] : [opening];
        private JsonElement? _first;

        public async Task<JsonElement> FirstTurnAsync() => _first ??= await test.ToolAsync(_callId, "intake_update", new JsonObject { ["statement"] = opening });

        public async Task ExpectQuestionAsync(string questionId, string text)
        {
            var result = await FirstTurnAsync();
            Assert.Equal(("ask", questionId, text), (result.GetProperty("action").GetString(), result.GetProperty("questionId").GetString(), result.GetProperty("text").GetString()));
        }

        public Task<JsonElement> TurnAsync(string said, params (string Id, object Value)[] answers)
        {
            _callerLines.Add(said);
            return test.ToolAsync(_callId, "intake_update", new JsonObject
            {
                ["statement"] = said,
                ["answers"] = new JsonArray([.. answers.Select(a => (JsonNode)new JsonObject
                {
                    ["questionId"] = a.Id,
                    ["value"] = a.Value is bool b ? JsonValue.Create(b) : JsonValue.Create((string)a.Value),
                })]),
            });
        }

        public async Task AnswerAsync(string said, (string Id, object Value) answer, string nextQuestion)
        {
            var result = await TurnAsync(said, answer);
            Assert.Equal(("ask", nextQuestion), (result.GetProperty("action").GetString(), result.GetProperty("questionId").GetString()));
        }

        public async Task CompleteAsync(string said, (string Id, object Value) answer, string next, string urgency)
        {
            var result = await TurnAsync(said, answer);
            Assert.Equal(("complete", next, urgency), (result.GetProperty("action").GetString(), result.GetProperty("next").GetString(), result.GetProperty("urgency").GetString()));
        }

        public Task<JsonElement> ToolAsync(string tool, string arguments) => test.ToolAsync(_callId, tool, JsonNode.Parse(arguments)!);

        /// <summary>Up to three times are offered; the caller takes the first. Returns its spoken time.</summary>
        public async Task<string> BookFirstSlotAsync(string name, string address)
        {
            var slots = await ToolAsync("check_availability", "{}");
            var offered = slots.GetProperty("slots").EnumerateArray().ToList();
            Assert.InRange(offered.Count, 1, 3);
            _callerLines.Add($"The first one. {name}, this number, {address}.");
            var booked = await test.ToolAsync(_callId, "book_appointment", new JsonObject
            {
                ["slotId"] = offered[0].GetProperty("slotId").GetString(),
                ["name"] = name,
                ["address"] = address,
            });
            Assert.Equal("booked", booked.GetProperty("action").GetString());
            return booked.GetProperty("time").GetString()!;
        }

        public async Task CaptureLeadAsync(string said, string name)
        {
            _callerLines.Add(said);
            var result = await test.ToolAsync(_callId, "capture_lead", new JsonObject { ["name"] = name });
            Assert.Equal("lead_captured", result.GetProperty("action").GetString());
        }

        /// <summary>The end-of-call report, its transcript the greeting and the caller's lines.</summary>
        public Task HangUpAsync() => test.ReportAsync(_callId, _callerLines);

        public Task<Detail> DashboardAsync() => test.DashboardAsync(_callId);
    }

    private async Task<JsonElement> ToolAsync(string callId, string tool, JsonNode arguments)
    {
        var body = Body("0003-tool-calls.json", callId);
        body["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = "tc-" + Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        });
        var entry = (await PostAsync(body)).GetProperty("results")[0];
        Assert.False(entry.TryGetProperty("error", out var error), $"{tool}: {error}");
        return JsonDocument.Parse(entry.GetProperty("result").GetString()!).RootElement.Clone();
    }

    private async Task ReportAsync(string callId, IReadOnlyList<string> callerLines)
    {
        var body = Body("0005-end-of-call-report.json", callId);
        var messages = new JsonArray(new JsonObject
        {
            ["role"] = "bot",
            ["message"] = "Thanks for calling Main Street Home Services. I'm an AI assistant. How can I help?",
            ["secondsFromStart"] = 1.2,
        });
        for (var i = 0; i < callerLines.Count; i++)
        {
            messages.Add(new JsonObject { ["role"] = "user", ["message"] = callerLines[i], ["secondsFromStart"] = 5.0 + (i * 6) });
            messages.Add(new JsonObject { ["role"] = "bot", ["message"] = "Thanks.", ["secondsFromStart"] = 7.0 + (i * 6) });
        }

        body["message"]!["artifact"]!["messages"] = messages;
        await PostAsync(body);
    }

    private async Task<Detail> DashboardAsync(string callId)
    {
        var list = await GetAsync("/api/conversations");
        var conversationId = await ConversationIdAsync(callId);
        Assert.Contains(list.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == conversationId);
        var json = await GetAsync("/api/conversations/" + conversationId);
        var summary = json.GetProperty("summary");
        string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new Detail(
            json,
            Text(json, "outcome"),
            Text(summary, "trade"),
            Text(summary, "urgency"),
            Text(summary, "technicianSummary"),
            [.. json.GetProperty("safetyFlags").EnumerateArray().Select(f => f.GetString())]);
    }

    private async Task<string> ConversationIdAsync(string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new Amazon.DynamoDBv2.Model.GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { ["PK"] = new() { S = "CALL#" + callId }, ["SK"] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        Assert.Equal("demo-main-street", claim["TenantId"].S);
        return claim["ConversationId"].S;
    }

    private static JsonNode Body(string fixture, string callId)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "tool-call-and-end-call", fixture)))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        return JsonNode.Parse(body.ToJsonString().Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
    }

    private async Task<JsonElement> PostAsync(JsonNode body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DashboardTestHost.Token("demo-owner"));
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    /// <summary>The real API on a test table seeded from seed/demo-tenant.json, with dashboard sign-in for demo-owner.</summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public HttpClient Client { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.UseSetting("Authentication:Schemes:Bearer:ValidIssuer", DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:ValidAudiences:0", DashboardTestHost.Audience);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Issuer", DashboardTestHost.Issuer);
                web.UseSetting("Authentication:Schemes:Bearer:SigningKeys:0:Value", Convert.ToBase64String(DashboardTestHost.SigningKey));
            });
            Client = _app.CreateClient();

            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "DispatchAi.slnx")))
            {
                root = Path.GetDirectoryName(root)!;
            }

            await _app.Services.GetRequiredService<TenantSeeder>().SeedAsync(TenantSeeder.Load(Path.Combine(root, "seed", "demo-tenant.json")), TestContext.Current.CancellationToken);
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
