using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Telephony;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Conversations;
using DispatchAi.Infrastructure.Leads;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Profiles;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Webhooks;

/// <summary>
/// Task 7.4: <c>check_availability</c>, <c>book_appointment</c> and <c>capture_lead</c> on the M4 use cases, and the
/// life-safety lead on escalation (call-safety spec), as whole calls through the real API on DynamoDB Local. The test
/// tenant offers plumbing, serves postal code 62701 and is open every day, so free slots always exist.
/// </summary>
public sealed class CallToolFlowTests(CallToolFlowTests.Host host) : IClassFixture<CallToolFlowTests.Host>
{
    private const string Secret = "call-flow-test-secret-6e0a";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string Caller = "+15555550123";
    private const string Address = "1 Main Street, Springfield 62701";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- booking ---

    [Fact]
    public async Task A_complete_leak_intake_is_offered_times_and_booked()
    {
        var call = await CompletedLeakIntakeAsync();

        var slots = await ToolAsync(call, "check_availability", "{}");
        Assert.Equal("slots", slots.GetProperty("action").GetString());
        var offered = slots.GetProperty("slots").EnumerateArray().ToList();
        Assert.InRange(offered.Count, 1, 3);

        var booked = await ToolAsync(call, "book_appointment", $$"""{ "slotId": "{{offered[0].GetProperty("slotId").GetString()}}", "name": "Pat Tester", "address": "{{Address}}" }""");

        Assert.Equal("booked", booked.GetProperty("action").GetString());
        Assert.Equal(offered[0].GetProperty("time").GetString(), booked.GetProperty("time").GetString());
        Assert.True(booked.GetProperty("confirmPhone").GetBoolean()); // the caller ID was used
        var conversation = await ConversationAsync(call);
        Assert.NotNull(conversation.AppointmentId);
        Assert.Equal("Pat Tester", conversation.CallerName); // dashboard-redesign task 2.1

        // The slot is gone for the next caller.
        var next = await ToolAsync(await CompletedLeakIntakeAsync(), "check_availability", "{}");
        Assert.DoesNotContain(next.GetProperty("slots").EnumerateArray(), s => s.GetProperty("slotId").GetString() == offered[0].GetProperty("slotId").GetString());

        // After the call, the stored outcome is "booked".
        await ReportAsync(call);
        Assert.Equal(ConversationOutcome.Booked, (await ConversationAsync(call)).Outcome);
    }

    // Found on a real test call: after booking, the model booked again (new tool-call id) to "confirm" the number.
    [Fact]
    public async Task A_call_that_already_has_a_booking_is_never_booked_again()
    {
        var call = await CompletedLeakIntakeAsync();
        var slots = (await ToolAsync(call, "check_availability", "{}")).GetProperty("slots").EnumerateArray().Select(s => s.GetProperty("slotId").GetString()).ToList();
        var first = await ToolAsync(call, "book_appointment", $$"""{ "slotId": "{{slots[0]}}", "name": "Pat Tester", "address": "{{Address}}" }""");

        var second = await ToolAsync(call, "book_appointment", $$"""{ "slotId": "{{slots[1]}}", "name": "Pat Tester", "address": "{{Address}}", "phone": "(217) 555-0142" }""");

        Assert.Equal("already_booked", second.GetProperty("action").GetString());
        Assert.Equal(first.GetProperty("time").GetString(), second.GetProperty("time").GetString());
        Assert.Equal(1, await CountAsync("APPT#", await ConversationIdAsync(call)));
        var stillFree = await ToolAsync(await CompletedLeakIntakeAsync(), "check_availability", "{}");
        Assert.Contains(stillFree.GetProperty("slots").EnumerateArray(), s => s.GetProperty("slotId").GetString() == slots[1]);
    }

    // Found on a real test call: a booking for "Caller".
    [Theory]
    [InlineData("Caller")]
    [InlineData("the customer.")]
    [InlineData("Unknown")]
    public async Task A_placeholder_name_is_not_accepted(string name)
    {
        var call = await CompletedLeakIntakeAsync();
        var slot = (await ToolAsync(call, "check_availability", "{}")).GetProperty("slots")[0].GetProperty("slotId").GetString();

        var booking = await ToolEntryAsync(call, "book_appointment", $$"""{ "slotId": "{{slot}}", "name": "{{name}}", "address": "{{Address}}" }""");
        var lead = await ToolAsync(call, "capture_lead", $$"""{ "name": "{{name}}" }""");

        Assert.Contains("'name' (ask the caller for their name)", booking.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal("missing", lead.GetProperty("action").GetString());
        Assert.Contains("name", lead.GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.Null((await ConversationAsync(call)).AppointmentId);
    }

    [Fact]
    public async Task Booking_before_intake_is_complete_asks_the_next_question_instead()
    {
        var call = NewCallId();
        await ToolAsync(call, "intake_update", """{ "statement": "I have a leak" }""");

        var result = await ToolAsync(call, "check_availability", "{}");

        Assert.Equal(("ask", "leak_location"), (result.GetProperty("action").GetString(), result.GetProperty("questionId").GetString()));
    }

    [Fact]
    public async Task An_address_outside_the_service_area_is_refused()
    {
        var call = await CompletedLeakIntakeAsync();
        var slot = (await ToolAsync(call, "check_availability", "{}")).GetProperty("slots")[0].GetProperty("slotId").GetString();

        var result = await ToolAsync(call, "book_appointment", $$"""{ "slotId": "{{slot}}", "name": "Pat", "address": "9 Far Road, Chicago 60601" }""");

        Assert.Equal("refused", result.GetProperty("action").GetString());
        Assert.Contains("60601", result.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Null((await ConversationAsync(call)).AppointmentId);
    }

    [Fact]
    public async Task A_made_up_slot_id_is_an_error()
    {
        var entry = await ToolEntryAsync(await CompletedLeakIntakeAsync(), "book_appointment", $$"""{ "slotId": "tomorrow at 9", "name": "Pat", "address": "{{Address}}" }""");

        Assert.Contains("'slotId' is not one check_availability returned", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    // --- spec: "Booking attempt after escalation" ---

    [Fact]
    public async Task Booking_attempt_after_escalation_returns_the_script_and_books_nothing()
    {
        var freeSlot = (await ToolAsync(await CompletedLeakIntakeAsync(), "check_availability", "{}")).GetProperty("slots")[0].GetProperty("slotId").GetString();
        var call = NewCallId();
        var escalation = await ToolAsync(call, "intake_update", """{ "statement": "the outlet is sparking and there's a burning smell" }""");

        var availability = await ToolAsync(call, "check_availability", "{}");
        var booking = await ToolAsync(call, "book_appointment", $$"""{ "slotId": "{{freeSlot}}", "name": "Pat Tester", "address": "{{Address}}" }""");

        Assert.Equal("safety", escalation.GetProperty("action").GetString());
        Assert.All([availability, booking], r =>
        {
            Assert.Equal("safety", r.GetProperty("action").GetString());
            Assert.Equal(escalation.GetProperty("script").GetString(), r.GetProperty("script").GetString());
        });
        Assert.Null((await ConversationAsync(call)).AppointmentId);
        var stillFree = await ToolAsync(await CompletedLeakIntakeAsync(), "check_availability", "{}");
        Assert.Contains(stillFree.GetProperty("slots").EnumerateArray(), s => s.GetProperty("slotId").GetString() == freeSlot);
    }

    // --- spec: "Lead from caller ID" ---

    [Fact]
    public async Task An_escalated_call_gets_one_life_safety_lead_from_the_caller_id_and_is_flagged()
    {
        var call = NewCallId();

        await ToolAsync(call, "intake_update", """{ "statement": "I smell gas in the basement" }""");

        // The lead exists as soon as the escalating turn is answered, with nothing more asked of the caller.
        var conversation = await ConversationAsync(call);
        Assert.NotNull(conversation.LeadId);
        var lead = await LeadStore().GetAsync(conversation.LeadId, Ct);
        Assert.NotNull(lead);
        Assert.Equal((Caller, true), (lead.Phone, lead.PhoneFromCallerId));
        Assert.Contains(SummaryBuilder.LifeSafetyFlag, lead.SafetyFlags);
        Assert.Equal(UrgencyLevel.Urgent, lead.Urgency);

        // Later turns and a capture_lead attempt add no second lead.
        await ToolAsync(call, "intake_update", """{ "statement": "should I open a window?" }""");
        var capture = await ToolAsync(call, "capture_lead", """{ "name": "Pat Tester" }""");
        Assert.Equal("safety", capture.GetProperty("action").GetString());
        Assert.Equal(conversation.LeadId, (await ConversationAsync(call)).LeadId);
        Assert.Null((await LeadStore().GetAsync(conversation.LeadId, Ct))!.Name); // the life-safety lead is unchanged

        await ReportAsync(call);
        var reported = await ConversationAsync(call);
        Assert.Equal(ConversationOutcome.SafetyEscalated, reported.Outcome);
        Assert.Contains(SummaryBuilder.LifeSafetyFlag, reported.SafetyFlags);
    }

    // --- spec: "No further questions after escalation" ---

    [Fact]
    public async Task No_further_questions_after_a_gas_escalation()
    {
        var call = NewCallId();
        var first = await ToolAsync(call, "intake_update", """{ "statement": "there's a rotten egg smell by the water heater" }""");

        var again = await ToolAsync(call, "intake_update", """{ "statement": "my water heater is also leaking", "answers": [ { "questionId": "leak_location", "value": "ceiling" } ] }""");

        Assert.Equal("gas_odor", (await SessionStateAsync(call)).EscalatedRuleId);
        Assert.Equal(("safety", first.GetProperty("script").GetString()), (again.GetProperty("action").GetString(), again.GetProperty("script").GetString()));
        Assert.False(again.TryGetProperty("questionId", out _));
    }

    // --- capture_lead ---

    [Fact]
    public async Task A_callback_request_is_stored_with_the_intake_urgency_and_linked_to_the_call()
    {
        var call = await CompletedLeakIntakeAsync();

        var result = await ToolAsync(call, "capture_lead", """{ "name": "Pat Tester", "urgency": "routine" }""");

        Assert.Equal(("lead_captured", true), (result.GetProperty("action").GetString(), result.GetProperty("confirmPhone").GetBoolean()));
        var lead = await LeadStore().GetAsync((await ConversationAsync(call)).LeadId!, Ct);
        Assert.Equal(("Pat Tester", Caller, UrgencyLevel.Urgent), (lead!.Name, lead.Phone, lead.Urgency)); // the model's "routine" is ignored
        Assert.Empty(lead.SafetyFlags);
    }

    [Fact]
    public async Task A_callback_request_without_any_number_asks_for_one()
    {
        var call = NewCallId();
        await ToolAsync(call, "intake_update", """{ "statement": "my kitchen drain is clogged" }""", withCallerId: false);

        var result = await ToolAsync(call, "capture_lead", """{ "name": "Pat Tester" }""", withCallerId: false);

        Assert.Equal("missing", result.GetProperty("action").GetString());
        Assert.Equal(["phone"], result.GetProperty("fields").EnumerateArray().Select(f => f.GetString()));
        Assert.Null((await ConversationAsync(call)).LeadId);
    }

    // --- task 7.5, spec: "Tool calls are idempotent per tool-call identifier" ---

    [Fact]
    public async Task Duplicate_booking_delivery_repeats_the_confirmation_and_books_once()
    {
        var call = await CompletedLeakIntakeAsync();
        var slot = (await ToolAsync(call, "check_availability", "{}")).GetProperty("slots")[0].GetProperty("slotId").GetString();
        var arguments = $$"""{ "slotId": "{{slot}}", "name": "Pat Tester", "address": "{{Address}}" }""";

        var first = await ToolEntryAsync(call, "book_appointment", arguments, toolCallId: "tc9");
        var appointment = (await ConversationAsync(call)).AppointmentId;
        var again = await ToolEntryAsync(call, "book_appointment", arguments, toolCallId: "tc9");

        Assert.Equal("booked", JsonDocument.Parse(first.GetProperty("result").GetString()!).RootElement.GetProperty("action").GetString());
        Assert.Equal(first.GetProperty("result").GetString(), again.GetProperty("result").GetString()); // not "slot_taken"
        Assert.Equal(appointment, (await ConversationAsync(call)).AppointmentId);
        Assert.Equal(1, await CountAsync("APPT#", await ConversationIdAsync(call)));
    }

    [Fact]
    public async Task Concurrent_duplicate_deliveries_create_exactly_one_lead_with_the_same_result()
    {
        var call = await CompletedLeakIntakeAsync();

        var entries = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => ToolEntryAsync(call, "capture_lead", """{ "name": "Pat Tester" }""", toolCallId: "tc5")));

        Assert.Equal(entries[0].GetProperty("result").GetString(), entries[1].GetProperty("result").GetString());
        Assert.Equal("lead_captured", JsonDocument.Parse(entries[0].GetProperty("result").GetString()!).RootElement.GetProperty("action").GetString());
        Assert.Equal(1, await CountAsync("LEAD#", await ConversationIdAsync(call)));
    }

    // call-flow-fixes task 1.2, spec "Request given in two pieces" (run 2, call 2: "my name is Ram, and" … "the number is 4 0 2 …").
    [Fact]
    public async Task A_request_given_in_two_pieces_is_one_request_with_both()
    {
        var call = await CompletedLeakIntakeAsync();

        await ToolEntryAsync(call, "capture_lead", """{ "name": "Ram" }""", toolCallId: "tc-a");
        await ToolEntryAsync(call, "capture_lead", """{ "phone": "4 0 2 3 5 8 6 2 9 5" }""", toolCallId: "tc-b");

        var conversation = await ConversationAsync(call);
        Assert.Equal(1, await CountAsync("LEAD#", conversation.Id));
        var lead = (await LeadStore().GetAsync(conversation.LeadId!, Ct))!;
        Assert.Equal(("Ram", "+14023586295", false), (lead.Name, lead.Phone, lead.PhoneFromCallerId));
        Assert.Equal("Ram", conversation.CallerName); // dashboard-redesign task 2.1: searchable by name
    }

    [Fact]
    public async Task A_later_piece_without_a_number_keeps_the_number_the_caller_gave()
    {
        var call = await CompletedLeakIntakeAsync();

        await ToolAsync(call, "capture_lead", """{ "name": "Ram", "phone": "402 358 6295" }""");
        await ToolAsync(call, "capture_lead", """{ "name": "Ram Patel" }""");

        var lead = (await LeadStore().GetAsync((await ConversationAsync(call)).LeadId!, Ct))!;
        Assert.Equal(("Ram Patel", "+14023586295"), (lead.Name, lead.Phone));
        Assert.Equal("Ram Patel", (await ConversationAsync(call)).CallerName); // updated by the second piece
    }

    [Fact]
    public async Task A_stored_error_is_repeated_too()
    {
        var call = await CompletedLeakIntakeAsync();

        var first = await ToolEntryAsync(call, "book_appointment", """{ "slotId": "not-a-slot", "name": "Pat", "address": "1 Main St 62701" }""", toolCallId: "tc-err");
        var again = await ToolEntryAsync(call, "book_appointment", """{ "slotId": "not-a-slot", "name": "Pat", "address": "1 Main St 62701" }""", toolCallId: "tc-err");

        Assert.Equal(first.GetProperty("error").GetString(), again.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Concurrent_escalating_turns_create_one_life_safety_lead()
    {
        var call = NewCallId();
        await ToolAsync(call, "intake_update", """{ "statement": "my kitchen drain is clogged" }""");

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ToolAsync(call, "intake_update", """{ "statement": "wait, I smell gas now" }""")));

        Assert.Equal(1, await CountAsync("LEAD#", await ConversationIdAsync(call)));
    }

    // --- call-flow-fixes task 2.3: next steps in the tool results (design F5) ---

    [Fact]
    public async Task Offered_times_come_with_the_booking_steps_including_the_text_question()
    {
        var call = await CompletedLeakIntakeAsync();

        var slots = await ToolAsync(call, "check_availability", "{}");

        Assert.NotEmpty(slots.GetProperty("slots").EnumerateArray());
        var say = slots.GetProperty("say").GetString()!;
        Assert.Contains("get their name, the service address with its postal code and the callback number", say, StringComparison.Ordinal);
        Assert.Contains("ask whether they would like a text confirmation", say, StringComparison.Ordinal);
        Assert.Contains("call book_appointment once", say, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_completed_intake_names_its_next_step()
    {
        var call = NewCallId();
        await ToolAsync(call, "intake_update", """{ "statement": "Hi, I have a leak in my kitchen ceiling." }""");

        var done = await ToolAsync(call, "intake_update", """
            { "statement": "yes it's dripping steadily, nothing electrical near it, started an hour ago",
              "answers": [ { "questionId": "water_flowing_now", "value": true }, { "questionId": "near_electrical", "value": false },
                           { "questionId": "started_when", "value": "an hour ago" } ] }
            """);

        Assert.Equal(("complete", "offer_booking"), (done.GetProperty("action").GetString(), done.GetProperty("next").GetString()));
        Assert.Contains("Call check_availability", done.GetProperty("say").GetString(), StringComparison.Ordinal);
    }

    // --- helpers ---

    private static string NewCallId() => Guid.NewGuid().ToString();

    /// <summary>A new call whose leak intake is complete (manual test call 1, without the tenant's extra question).</summary>
    private async Task<string> CompletedLeakIntakeAsync()
    {
        var call = NewCallId();
        await ToolAsync(call, "intake_update", """{ "statement": "Hi, I have a leak in my kitchen ceiling." }""");
        var done = await ToolAsync(call, "intake_update", """
            { "statement": "from the ceiling, dripping steadily, nothing electrical near it, started an hour ago",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": true },
                           { "questionId": "near_electrical", "value": false }, { "questionId": "started_when", "value": "an hour ago" } ] }
            """);
        Assert.Equal(("complete", "offer_booking"), (done.GetProperty("action").GetString(), done.GetProperty("next").GetString()));
        return call;
    }

    private async Task<JsonElement> ToolAsync(string callId, string tool, string arguments, bool withCallerId = true)
    {
        var entry = await ToolEntryAsync(callId, tool, arguments, withCallerId);
        Assert.False(entry.TryGetProperty("error", out var error), $"{tool}: {error}");
        return JsonDocument.Parse(entry.GetProperty("result").GetString()!).RootElement.Clone();
    }

    private async Task<JsonElement> ToolEntryAsync(string callId, string tool, string arguments, bool withCallerId = true, string? toolCallId = null)
    {
        var body = Body("tool-call-and-end-call/0003-tool-calls.json", callId, withCallerId);
        body["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = toolCallId ?? "tc-" + Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(arguments) },
        });
        return (await PostAsync(body)).GetProperty("results")[0].Clone();
    }

    /// <summary>The recorded end-of-call report for this call: its caller turns are harmless ("And the test?").</summary>
    private Task ReportAsync(string callId) => PostAsync(Body("tool-call-and-end-call/0005-end-of-call-report.json", callId, withCallerId: true));

    private JsonNode Body(string fixture, string callId, bool withCallerId)
    {
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, fixture)))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        body = JsonNode.Parse(body.ToJsonString().Replace(FixtureNumberId, host.NumberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
        if (!withCallerId)
        {
            body["message"]!.AsObject().Remove("customer");
            body["message"]!["call"]!.AsObject().Remove("customer");
        }

        return body;
    }

    private async Task<JsonElement> PostAsync(JsonNode body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    private async Task<string> ConversationIdAsync(string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + callId }, [DispatchTable.SortKey] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        Assert.Equal(host.TenantId, claim["TenantId"].S);
        return claim["ConversationId"].S;
    }

    /// <summary>The tenant's items of one kind (<c>APPT#</c>, <c>LEAD#</c>) that belong to this conversation.</summary>
    private async Task<int> CountAsync(string sortKeyPrefix, string conversationId)
    {
        var count = 0;
        Dictionary<string, AttributeValue>? start = null;
        do
        {
            var page = await host.Table.Client.QueryAsync(new QueryRequest
            {
                TableName = host.Table.TableName,
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :prefix)",
                ExpressionAttributeValues = new() { [":pk"] = new() { S = "T#" + host.TenantId }, [":prefix"] = new() { S = sortKeyPrefix } },
                ExclusiveStartKey = start,
                ConsistentRead = true,
            }, Ct);
            count += page.Items.Count(item => item.Values.Any(v => v.S?.Contains(conversationId, StringComparison.Ordinal) == true));
            start = page.LastEvaluatedKey is { Count: > 0 } next ? next : null;
        }
        while (start is not null);

        return count;
    }

    private async Task<Conversation> ConversationAsync(string callId)
    {
        var context = host.Context();
        var store = new DynamoConversationStore(new TenantScopedTable(host.Table.Client, context, host.Options), new PlatformTable(host.Table.Client, host.Options), new TenantKeys(context), context);
        return (await store.GetAsync(await ConversationIdAsync(callId), Ct))!;
    }

    private async Task<IntakeState> SessionStateAsync(string callId)
    {
        var context = host.Context();
        var store = new Infrastructure.Intake.DynamoIntakeSessionStore(new TenantScopedTable(host.Table.Client, context, host.Options), new TenantKeys(context), TimeProvider.System);
        return (await store.GetAsync(await ConversationIdAsync(callId), Ct))!.State;
    }

    private ILeadStore LeadStore()
    {
        var context = host.Context();
        return new DynamoLeadStore(new TenantScopedTable(host.Table.Client, context, host.Options), new TenantKeys(context));
    }

    /// <summary>One test table with the tenant, its number and profile, and one API host on it.</summary>
    public sealed class Host : IAsyncLifetime
    {
        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public string TenantId { get; } = $"tenant-{Guid.NewGuid():N}";

        public string NumberId { get; } = Guid.NewGuid().ToString();

        public HttpClient Client { get; private set; } = null!;

        public IOptions<DynamoDbOptions> Options => Microsoft.Extensions.Options.Options.Create(new DynamoDbOptions { TableName = Table.TableName });

        public TenantContext Context()
        {
            var context = new TenantContext();
            context.Set(TenantId);
            return context;
        }

        public async ValueTask InitializeAsync()
        {
            var ct = TestContext.Current.CancellationToken;
            await Table.InitializeAsync();
            var context = Context();
            var e164 = "+1217" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await new DynamoPhoneNumberStore(new PlatformTable(Table.Client, Options), context).AssignAsync(new PhoneNumberAssignment(e164, VapiTenantResolver.Provider, NumberId), ct);
            await new DynamoBusinessProfileStore(new TenantScopedTable(Table.Client, context, Options), new TenantKeys(context), TimeProvider.System).SaveAsync(new BusinessProfile(
                "Main Street Plumbing", "America/Chicago",
                [.. Enum.GetValues<DayOfWeek>().Select(day => new BusinessHours(day, new TimeOnly(0, 0), new TimeOnly(23, 30)))],
                "Springfield", ["62701"], "Thanks for calling. I'm an AI assistant.", "", "", ["plumbing"]), ct);

            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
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
