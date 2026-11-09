using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DispatchAi.IntegrationTests.Notifications;

/// <summary>
/// Notifications tasks 3.1–3.4 as whole calls through the real webhook, on DynamoDB Local with the fake sender
/// (<c>Notifications:Sender = fake</c>). Tenants A and B each have one notification address. Tool budget: 2 s.
/// </summary>
public sealed class NotificationFlowTests(NotificationFlowTests.Host host) : IClassFixture<NotificationFlowTests.Host>, IDisposable
{
    private const string Secret = "notification-flow-test-secret-7d2a";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string Address = "1 Main Street, Springfield 62701";
    private const string FixtureCaller = "+15555550123";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi", "tool-call-and-end-call");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeEmailSender Email => host.Email;

    public void Dispose() => Email.Reset();

    // --- task 3.1: safety ---

    [Fact]
    public async Task Gas_odour_escalates_and_emails_the_tenants_address()
    {
        var call = NewCallId();

        var reply = await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");

        Assert.Equal("safety", reply.GetProperty("action").GetString());
        var conversationId = await ConversationIdAsync(call);
        var email = Assert.Single(EmailsFor(conversationId));
        Assert.Equal([Host.AddressA], email.To);
        Assert.StartsWith("[SAFETY] Gas odor: call back now", email.Subject, StringComparison.Ordinal);
        Assert.Contains("Callback number: " + FixtureCaller, email.Body, StringComparison.Ordinal);
        Assert.Contains($"{Host.Dashboard}/conversations/{conversationId}", email.Body, StringComparison.Ordinal);
        Assert.Equal(NotificationStatus.Sent, (await RecordsAsync(host.TenantA, conversationId)).Single().Status);
    }

    [Theory]
    [InlineData("failing")]
    [InlineData("slow")]
    public async Task Email_service_down_during_an_escalation_still_answers_the_script_in_time(string mode)
    {
        if (mode == "slow")
        {
            Email.Delay = TimeSpan.FromSeconds(30);
        }
        else
        {
            Email.Failing = EmailFailure.Unavailable;
        }

        var call = NewCallId();
        var timer = Stopwatch.StartNew();
        var reply = await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");
        timer.Stop();

        Assert.Equal("safety", reply.GetProperty("action").GetString());
        Assert.Contains("gas", reply.GetProperty("script").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(Host.BudgetMilliseconds), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
        var record = (await RecordsAsync(host.TenantA, await ConversationIdAsync(call))).Single();
        Assert.Equal(NotificationStatus.Failed, record.Status);
        Assert.Equal(mode == "slow" ? NotificationService.Timeout : "unavailable", record.Reason);
    }

    // --- task 3.2: urgent requests ---

    [Fact]
    public async Task Urgent_booking_is_emailed_with_the_time_and_address()
    {
        var call = await CompletedLeakAsync(host.NumberA, flowing: true);
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];

        Assert.Equal("booked", (await ToolAsync(host.NumberA, call, "book_appointment", BookArguments(slot))).GetProperty("action").GetString());

        var email = Assert.Single(EmailsFor(await ConversationIdAsync(call)));
        Assert.StartsWith("[URGENT] Booking: Active water leak, ", email.Subject, StringComparison.Ordinal);
        Assert.Contains("Booked for: " + slot.GetProperty("time").GetString(), email.Body, StringComparison.Ordinal);
        Assert.Contains("Address: " + Address, email.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Urgent_callback_request_is_emailed_with_the_callback_number()
    {
        var call = await CompletedLeakAsync(host.NumberA, flowing: true);

        var reply = await ToolAsync(host.NumberA, call, "capture_lead", """{ "name": "Pat Tester", "phone": "217-555-0188" }""");

        Assert.Equal("lead_captured", reply.GetProperty("action").GetString());
        var email = Assert.Single(EmailsFor(await ConversationIdAsync(call)));
        Assert.StartsWith("[URGENT] Callback request: Active water leak", email.Subject, StringComparison.Ordinal);
        Assert.Contains("Callback number: +12175550188", email.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Soon_booking_and_callback_are_not_emailed()
    {
        var call = await CompletedLeakAsync(host.NumberA, flowing: false); // "soon": water is not flowing
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];
        Assert.Equal("booked", (await ToolAsync(host.NumberA, call, "book_appointment", BookArguments(slot))).GetProperty("action").GetString());
        Assert.Equal("lead_captured", (await ToolAsync(host.NumberA, call, "capture_lead", """{ "name": "Pat Tester" }""")).GetProperty("action").GetString());
        await ReportAsync(host.NumberA, call);

        var conversationId = await ConversationIdAsync(call);
        Assert.Empty(EmailsFor(conversationId));
        Assert.DoesNotContain(await RecordsAsync(host.TenantA, conversationId), r => r.Kind is NotificationKind.UrgentBooking or NotificationKind.UrgentCallback);
    }

    [Fact]
    public async Task Routine_booking_is_not_emailed()
    {
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "my kitchen sink drain is clogged" }""");
        var done = await ToolAsync(host.NumberA, call, "intake_update", """
            { "statement": "the kitchen sink, no it is not backing up, no other drains are slow, it started yesterday",
              "answers": [ { "questionId": "drain_location", "value": "kitchen_sink" }, { "questionId": "water_backing_up", "value": false },
                           { "questionId": "multiple_fixtures_affected", "value": false }, { "questionId": "started_when", "value": "yesterday" } ] }
            """);
        Assert.Equal("complete", done.GetProperty("action").GetString());
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];

        Assert.Equal("booked", (await ToolAsync(host.NumberA, call, "book_appointment", BookArguments(slot))).GetProperty("action").GetString());

        Assert.Empty(EmailsFor(await ConversationIdAsync(call)));
        Assert.Equal(0, Email.Attempts);
    }

    // --- task 3.3: retries and duplicates ---

    [Fact]
    public async Task Failed_alert_is_sent_at_the_next_tool_call()
    {
        // A tool that does not trigger alerts itself, so only the dispatcher's retry can send it.
        var call = await CompletedLeakAsync(host.NumberA, flowing: true);
        Email.Failing = EmailFailure.Unavailable;
        await ToolAsync(host.NumberA, call, "capture_lead", """{ "name": "Pat Tester", "phone": "217-555-0188" }""");
        var conversationId = await ConversationIdAsync(call);
        Assert.Equal(NotificationStatus.Failed, (await RecordsAsync(host.TenantA, conversationId)).Single(r => r.Kind == NotificationKind.UrgentCallback).Status);
        Email.Failing = null;

        await ToolAsync(host.NumberA, call, "check_availability", "{}");
        await ToolAsync(host.NumberA, call, "check_availability", "{}");

        Assert.Single(EmailsFor(conversationId));
        Assert.Equal((NotificationStatus.Sent, 2), (await RecordsAsync(host.TenantA, conversationId)).Where(r => r.Kind == NotificationKind.UrgentCallback).Select(r => (r.Status, r.Attempts)).Single());
    }

    [Fact]
    public async Task Later_turns_of_an_escalated_call_retry_its_failed_safety_email()
    {
        Email.Failing = EmailFailure.Unavailable;
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");
        Email.Failing = null;

        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "okay, we are outside now" }""");
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "thank you" }""");

        Assert.Single(EmailsFor(await ConversationIdAsync(call)));
    }

    [Fact]
    public async Task Failed_notification_is_sent_at_the_end_of_the_call()
    {
        Email.Failing = EmailFailure.Throttled;
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");
        Email.Failing = null;

        await ReportAsync(host.NumberA, call);
        await ReportAsync(host.NumberA, call); // Vapi may deliver the report twice

        var conversationId = await ConversationIdAsync(call);
        Assert.Single(EmailsFor(conversationId));
        Assert.Equal(NotificationStatus.Sent, (await RecordsAsync(host.TenantA, conversationId)).Single().Status);
    }

    [Fact]
    public async Task Duplicate_deliveries_send_one_email()
    {
        var call = NewCallId();
        const string escalating = """{ "statement": "I smell gas in the kitchen" }""";
        await ToolEntryAsync(host.NumberA, call, "intake_update", escalating, toolCallId: "tc-dup-" + call);
        await ToolEntryAsync(host.NumberA, call, "intake_update", escalating, toolCallId: "tc-dup-" + call);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ToolEntryAsync(host.NumberA, call, "intake_update", escalating)));

        Assert.Single(EmailsFor(await ConversationIdAsync(call)));
    }

    // --- task 3.4: tenants and logs ---

    [Fact]
    public async Task Another_tenants_addresses_are_never_used()
    {
        var callA = NewCallId();
        var callB = NewCallId();

        await ToolAsync(host.NumberA, callA, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");
        await ToolAsync(host.NumberB, callB, "intake_update", """{ "statement": "there is smoke coming from the water heater closet" }""");

        Assert.Equal([Host.AddressA], Assert.Single(EmailsFor(await ConversationIdAsync(callA))).To);
        Assert.Equal([Host.AddressB], Assert.Single(EmailsFor(await ConversationIdAsync(callB))).To);
        Assert.Empty(await RecordsAsync(host.TenantB, await ConversationIdAsync(callA)));
    }

    [Fact]
    public async Task Logs_carry_no_caller_details()
    {
        var before = host.Logs.Messages.Count; // only this test's lines: other tests' end-of-call logs mask the number to its last digits
        var safety = NewCallId();
        await ToolAsync(host.NumberA, safety, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");
        var booking = await CompletedLeakAsync(host.NumberA, flowing: true);
        var slot = (await ToolAsync(host.NumberA, booking, "check_availability", "{}")).GetProperty("slots")[0];
        await ToolAsync(host.NumberA, booking, "book_appointment", BookArguments(slot));
        Email.Failing = EmailFailure.Rejected; // and a failure, which logs too
        await ToolAsync(host.NumberA, NewCallId(), "intake_update", """{ "statement": "I smell gas in the kitchen" }""");

        var logs = host.Logs.Messages.Skip(before).ToList();
        Assert.Contains(logs, l => l.Contains("Notification Safety on call", StringComparison.Ordinal) && l.Contains(": Sent", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("Notification UrgentBooking on call", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("Notification Safety on call", StringComparison.Ordinal) && l.Contains("rejected", StringComparison.Ordinal));
        Assert.All(["5555550123", "0123", "Pat Tester", "1 Main Street", Host.AddressA, "Callback number", "Customer reports", "call back now"], detail =>
            Assert.DoesNotContain(logs, l => l.Contains(detail, StringComparison.Ordinal)));
    }

    // --- helpers ---

    private static string NewCallId() => Guid.NewGuid().ToString();

    private List<EmailMessage> EmailsFor(string conversationId) =>
        [.. Email.Sent.Where(e => e.Body.Contains("/conversations/" + conversationId, StringComparison.Ordinal))];

    private static string BookArguments(JsonElement slot) =>
        $$"""{ "slotId": "{{slot.GetProperty("slotId").GetString()}}", "name": "Pat Tester", "address": "{{Address}}" }""";

    private async Task<string> CompletedLeakAsync(string numberId, bool flowing)
    {
        var call = NewCallId();
        await ToolAsync(numberId, call, "intake_update", """{ "statement": "Hi, I have a leak in my kitchen ceiling." }""");
        var statement = flowing ? "from the ceiling, dripping steadily" : "from the ceiling, no it is not dripping now";
        var done = await ToolAsync(numberId, call, "intake_update", $$"""
            { "statement": "{{statement}}, nothing electrical near it, started an hour ago",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": {{(flowing ? "true" : "false")}} },
                           { "questionId": "near_electrical", "value": false }, { "questionId": "started_when", "value": "an hour ago" } ] }
            """);
        Assert.Equal("complete", done.GetProperty("action").GetString());
        return call;
    }

    private async Task<JsonElement> ToolAsync(string numberId, string callId, string tool, string arguments)
    {
        var entry = await ToolEntryAsync(numberId, callId, tool, arguments);
        Assert.False(entry.TryGetProperty("error", out var error), $"{tool}: {error}");
        return JsonDocument.Parse(entry.GetProperty("result").GetString()!).RootElement.Clone();
    }

    private async Task<JsonElement> ToolEntryAsync(string numberId, string callId, string tool, string arguments, string? toolCallId = null)
    {
        var body = Body("0003-tool-calls.json", numberId, callId);
        body["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = toolCallId ?? "tc-" + Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(arguments) },
        });
        return (await PostAsync(body)).GetProperty("results")[0].Clone();
    }

    /// <summary>The recorded end-of-call report for this call: its caller turns are harmless.</summary>
    private Task ReportAsync(string numberId, string callId) => PostAsync(Body("0005-end-of-call-report.json", numberId, callId));

    private static JsonNode Body(string fixture, string numberId, string callId)
    {
        var text = File.ReadAllText(Path.Combine(FixtureRoot, fixture));
        var fixtureCallId = JsonNode.Parse(text)!["message"]!["call"]!["id"]!.GetValue<string>();
        return JsonNode.Parse(text.Replace(FixtureNumberId, numberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
    }

    private async Task<JsonElement> PostAsync(JsonNode body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<string> ConversationIdAsync(string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + callId }, [DispatchTable.SortKey] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        return claim["ConversationId"].S;
    }

    private async Task<IReadOnlyList<NotificationRecord>> RecordsAsync(string tenantId, string conversationId)
    {
        IReadOnlyList<NotificationRecord> records = [];
        await host.InTenantAsync(tenantId, async services => records = await services.GetRequiredService<INotificationStore>().ListAsync(conversationId, Ct));
        return records;
    }

    /// <summary>Two tenants, each with a number, a profile open every day and one notification address.</summary>
    public sealed class Host : IAsyncLifetime
    {
        public const int BudgetMilliseconds = 2000;
        public const string AddressA = "owner-a@example.com";
        public const string AddressB = "owner-b@example.com";
        public const string Dashboard = "https://dash.example.com";

        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public string TenantA { get; } = $"tenant-{Guid.NewGuid():N}";

        public string TenantB { get; } = $"tenant-{Guid.NewGuid():N}";

        public string NumberA { get; } = Guid.NewGuid().ToString();

        public string NumberB { get; } = Guid.NewGuid().ToString();

        public HttpClient Client { get; private set; } = null!;

        public Webhooks.VapiWebhookTests.LogCapture Logs { get; } = new();

        public FakeEmailSender Email => _app!.Services.GetRequiredService<FakeEmailSender>();

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:ToolBudgetMilliseconds", BudgetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                web.UseSetting("Notifications:Sender", FakeEmailSender.SenderName);
                web.UseSetting("Notifications:DashboardBaseUrl", Dashboard);
                web.UseSetting("Notifications:SendTimeout", "00:00:00.500");
                web.UseSetting("Logging:LogLevel:Default", "Trace"); // capture every level: a leak at Debug is still a leak
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
            });
            Client = _app.CreateClient();

            foreach (var (tenant, number, address) in new[] { (TenantA, NumberA, AddressA), (TenantB, NumberB, AddressB) })
            {
                await InTenantAsync(tenant, async services =>
                {
                    await services.GetRequiredService<Application.Telephony.IPhoneNumberStore>().AssignAsync(
                        new PhoneNumberAssignment("+1217" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture), VapiTenantResolver.Provider, number),
                        TestContext.Current.CancellationToken);
                    await services.GetRequiredService<IBusinessProfileStore>().SaveAsync(new BusinessProfile(
                        "Main Street Plumbing", "America/Chicago",
                        [.. Enum.GetValues<DayOfWeek>().Select(day => new BusinessHours(day, new TimeOnly(0, 0), new TimeOnly(23, 30)))],
                        "Springfield", ["62701"], "Thanks for calling. I'm an AI assistant.", "", "", ["plumbing"]) { NotificationEmails = [address] },
                        TestContext.Current.CancellationToken);
                });
            }
        }

        public async Task InTenantAsync(string tenantId, Func<IServiceProvider, Task> action)
        {
            using var scope = _app!.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenantId);
            await action(scope.ServiceProvider);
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
