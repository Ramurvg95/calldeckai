using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Messaging;
using DispatchAi.Application.Notifications;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Messaging;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DispatchAi.IntegrationTests.Messaging;

/// <summary>
/// Caller-confirmations tasks 3.1 and 3.2 (logs) as whole calls through the real webhook, with the fake text sender
/// (<c>Messaging:Sender = fake</c>). Tool budget: 2 s.
/// </summary>
public sealed class ConfirmationFlowTests(ConfirmationFlowTests.Host host) : IClassFixture<ConfirmationFlowTests.Host>, IDisposable
{
    private const string Secret = "confirmation-flow-test-secret-2f81";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string Address = "1 Main Street, Springfield 62701";
    private const string FixtureCaller = "+15555550123";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi", "tool-call-and-end-call");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeTextSender Texts => host.Texts;

    public void Dispose() => Texts.Reset();

    [Fact]
    public async Task Caller_who_agrees_gets_one_booking_text_with_the_time_address_and_business_number()
    {
        var call = await CompletedLeakAsync();
        var slot = await FirstSlotAsync(call);

        Assert.Equal("booked", (await ToolAsync(call, "book_appointment", BookArguments(slot, consent: "true"))).GetProperty("action").GetString());

        var text = Assert.Single(Texts.Sent, t => t.Body.Contains(Address, StringComparison.Ordinal) && t.Body.Contains(slot.GetProperty("time").GetString()!, StringComparison.Ordinal));
        Assert.Equal(FixtureCaller, text.To);
        Assert.StartsWith("Main Street Plumbing via Calldeck AI: your appointment is confirmed for " + slot.GetProperty("time").GetString(), text.Body, StringComparison.Ordinal);
        Assert.Contains("Questions? Call " + ConfirmationTexts.Readable(host.BusinessNumber) + ".", text.Body, StringComparison.Ordinal);
        Assert.Equal((NotificationStatus.Sent, 1), Status(await RecordsAsync(call), NotificationKind.BookingConfirmation));
    }

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    [InlineData("\"yes\"")]
    public async Task Caller_who_declines_gets_no_text_and_the_booking_stands(string? consent)
    {
        var call = await CompletedLeakAsync();

        Assert.Equal("booked", (await ToolAsync(call, "book_appointment", BookArguments(await FirstSlotAsync(call), consent))).GetProperty("action").GetString());

        Assert.Equal(0, Texts.Attempts);
        var record = (await RecordsAsync(call)).Single(r => r.Kind == NotificationKind.BookingConfirmation);
        Assert.Equal((NotificationStatus.Skipped, NotificationService.NoConsent), (record.Status, record.Reason));
    }

    [Fact]
    public async Task Callback_request_with_consent_gets_a_text_without_a_time()
    {
        var call = await CompletedLeakAsync();

        await ToolAsync(call, "capture_lead", """{ "name": "Pat Tester", "phone": "217-555-0188", "textConfirmation": true }""");

        var text = Assert.Single(Texts.Sent, t => t.To == "+12175550188");
        Assert.StartsWith("Main Street Plumbing via Calldeck AI: we received your request and will call you back.", text.Body, StringComparison.Ordinal);
    }

    // call-flow-fixes task 1.2, spec "Consent given on the second call".
    [Fact]
    public async Task Consent_given_with_the_second_piece_sends_one_text_and_a_later_piece_keeps_it()
    {
        var call = await CompletedLeakAsync();

        await ToolAsync(call, "capture_lead", """{ "name": "Ram" }""");
        await ToolAsync(call, "capture_lead", """{ "phone": "217-555-0177", "textConfirmation": true }""");
        await ToolAsync(call, "capture_lead", """{ "name": "Ram Patel" }"""); // does not repeat the yes
        await ReportAsync(call);

        Assert.Single(Texts.Sent, t => t.To == "+12175550177");
        Assert.Equal(NotificationStatus.Sent, Status(await RecordsAsync(call), NotificationKind.CallbackConfirmation).Status);
    }

    [Fact]
    public async Task A_failed_text_is_still_sent_after_a_later_piece_without_the_yes()
    {
        var call = await CompletedLeakAsync();
        Texts.Failing = TextFailure.Unavailable;
        await ToolAsync(call, "capture_lead", """{ "name": "Ram", "phone": "217-555-0166", "textConfirmation": true }""");
        Texts.Failing = null;

        await ToolAsync(call, "capture_lead", """{ "name": "Ram Patel" }"""); // the retry runs with this piece
        await ReportAsync(call);

        Assert.Single(Texts.Sent, t => t.To == "+12175550166");
    }

    [Fact]
    public async Task Duplicate_delivery_sends_one_text()
    {
        var call = await CompletedLeakAsync();
        var arguments = BookArguments(await FirstSlotAsync(call), consent: "true");

        await ToolEntryAsync(call, "book_appointment", arguments, toolCallId: "tc-dup-" + call);
        await ToolEntryAsync(call, "book_appointment", arguments, toolCallId: "tc-dup-" + call);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ToolEntryAsync(call, "book_appointment", arguments))); // already booked
        await ReportAsync(call);

        Assert.Single(Texts.Sent, t => t.Body.Contains(Address, StringComparison.Ordinal));
        Assert.Equal(1, Texts.Attempts);
    }

    [Theory]
    [InlineData("failing")]
    [InlineData("slow")]
    public async Task Text_service_down_still_confirms_the_booking_in_time_and_the_text_is_sent_later(string mode)
    {
        var call = await CompletedLeakAsync();
        var slot = await FirstSlotAsync(call);
        if (mode == "slow")
        {
            Texts.Delay = TimeSpan.FromSeconds(30);
        }
        else
        {
            Texts.Failing = TextFailure.Unavailable;
        }

        var timer = Stopwatch.StartNew();
        var booked = await ToolAsync(call, "book_appointment", BookArguments(slot, consent: "true"));
        timer.Stop();

        Assert.Equal("booked", booked.GetProperty("action").GetString());
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(Host.BudgetMilliseconds), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
        Assert.Equal(NotificationStatus.Failed, Status(await RecordsAsync(call), NotificationKind.BookingConfirmation).Status);

        Texts.Reset(); // the service answers again
        await ReportAsync(call);

        Assert.Single(Texts.Sent);
        Assert.Equal(NotificationStatus.Sent, Status(await RecordsAsync(call), NotificationKind.BookingConfirmation).Status);
    }

    [Fact]
    public async Task Opted_out_caller_is_not_texted()
    {
        var number = NewNumber();
        await host.OptOuts.AddAsync(number, DateTimeOffset.UtcNow, Ct);
        var call = await CompletedLeakAsync();

        await ToolAsync(call, "book_appointment", BookArguments(await FirstSlotAsync(call), consent: "true", phone: number));

        Assert.Equal(0, Texts.Attempts);
        var record = (await RecordsAsync(call)).Single(r => r.Kind == NotificationKind.BookingConfirmation);
        Assert.Equal((NotificationStatus.Skipped, NotificationService.OptedOut), (record.Status, record.Reason));
    }

    [Fact]
    public async Task An_opt_out_reported_by_the_text_service_is_remembered()
    {
        var number = NewNumber();
        Texts.Failing = TextFailure.OptedOut;
        var first = await CompletedLeakAsync();
        await ToolAsync(first, "book_appointment", BookArguments(await FirstSlotAsync(first), consent: "true", phone: number));
        Texts.Reset();

        var second = await CompletedLeakAsync();
        await ToolAsync(second, "capture_lead", $$"""{ "name": "Pat Tester", "phone": "{{number}}", "textConfirmation": true }""");

        Assert.True(await host.OptOuts.IsOptedOutAsync(number, Ct));
        Assert.Equal(0, Texts.Attempts);
        Assert.Equal(NotificationService.OptedOut, (await RecordsAsync(first)).Single(r => r.Kind == NotificationKind.BookingConfirmation).Reason);
        Assert.Equal(NotificationService.OptedOut, (await RecordsAsync(second)).Single(r => r.Kind == NotificationKind.CallbackConfirmation).Reason);
    }

    [Fact]
    public async Task Logs_carry_no_text_body_or_unmasked_number()
    {
        var before = host.Logs.Messages.Count;
        var call = await CompletedLeakAsync();
        await ToolAsync(call, "book_appointment", BookArguments(await FirstSlotAsync(call), consent: "true"));
        Texts.Failing = TextFailure.Rejected;
        var failed = await CompletedLeakAsync();
        await ToolAsync(failed, "capture_lead", """{ "name": "Pat Tester", "textConfirmation": true }""");
        await ReportAsync(call);

        var logs = host.Logs.Messages.Skip(before).ToList();
        Assert.Contains(logs, l => l.Contains("Notification BookingConfirmation on call", StringComparison.Ordinal) && l.Contains("Sent (1 number)", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("Notification CallbackConfirmation on call", StringComparison.Ordinal) && l.Contains("rejected", StringComparison.Ordinal));
        Assert.All(["5555550123", "your appointment is confirmed", "we received your request", "Pat Tester", "1 Main Street", "Reply STOP"], detail =>
            Assert.DoesNotContain(logs, l => l.Contains(detail, StringComparison.Ordinal)));
    }

    // --- helpers ---

    private static string NewNumber() => "+1217555" + Random.Shared.Next(1000, 9999).ToString(CultureInfo.InvariantCulture);

    private static (NotificationStatus Status, int Recipients) Status(IReadOnlyList<NotificationRecord> records, NotificationKind kind) =>
        records.Where(r => r.Kind == kind).Select(r => (r.Status, r.Recipients)).Single();

    private static string BookArguments(JsonElement slot, string? consent, string? phone = null) =>
        $$"""{ "slotId": "{{slot.GetProperty("slotId").GetString()}}", "name": "Pat Tester", "address": "{{Address}}"{{(phone is null ? "" : $", \"phone\": \"{phone}\"")}}{{(consent is null ? "" : $", \"textConfirmation\": {consent}")}} }""";

    private async Task<JsonElement> FirstSlotAsync(string call) => (await ToolAsync(call, "check_availability", "{}")).GetProperty("slots")[0];

    private async Task<string> CompletedLeakAsync()
    {
        var call = Guid.NewGuid().ToString();
        await ToolAsync(call, "intake_update", """{ "statement": "Hi, I have a leak in my kitchen ceiling." }""");
        var done = await ToolAsync(call, "intake_update", """
            { "statement": "from the ceiling, dripping steadily, nothing electrical near it, started an hour ago",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": true },
                           { "questionId": "near_electrical", "value": false }, { "questionId": "started_when", "value": "an hour ago" } ] }
            """);
        Assert.Equal("complete", done.GetProperty("action").GetString());
        return call;
    }

    private async Task<JsonElement> ToolAsync(string callId, string tool, string arguments)
    {
        var entry = await ToolEntryAsync(callId, tool, arguments);
        Assert.False(entry.TryGetProperty("error", out var error), $"{tool}: {error}");
        return JsonDocument.Parse(entry.GetProperty("result").GetString()!).RootElement.Clone();
    }

    private async Task<JsonElement> ToolEntryAsync(string callId, string tool, string arguments, string? toolCallId = null)
    {
        var body = Body("0003-tool-calls.json", callId);
        body["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = toolCallId ?? "tc-" + Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(arguments) },
        });
        using var response = await PostAsync(body);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("results")[0].Clone();
    }

    private async Task ReportAsync(string callId)
    {
        using var response = await PostAsync(Body("0005-end-of-call-report.json", callId));
    }

    private JsonNode Body(string fixture, string callId)
    {
        var text = File.ReadAllText(Path.Combine(FixtureRoot, fixture));
        var fixtureCallId = JsonNode.Parse(text)!["message"]!["call"]!["id"]!.GetValue<string>();
        return JsonNode.Parse(text.Replace(FixtureNumberId, host.NumberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
    }

    private async Task<HttpResponseMessage> PostAsync(JsonNode body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    private async Task<IReadOnlyList<NotificationRecord>> RecordsAsync(string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + callId }, [DispatchTable.SortKey] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        IReadOnlyList<NotificationRecord> records = [];
        await host.InTenantAsync(async s => records = await s.GetRequiredService<INotificationStore>().ListAsync(claim["ConversationId"].S, Ct));
        return records;
    }

    public sealed class Host : IAsyncLifetime
    {
        public const int BudgetMilliseconds = 2000;

        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public string TenantId { get; } = $"tenant-{Guid.NewGuid():N}";

        public string NumberId { get; } = Guid.NewGuid().ToString();

        public string BusinessNumber { get; } = "+1217" + Random.Shared.Next(2_000_000, 9_999_999).ToString(CultureInfo.InvariantCulture);

        public HttpClient Client { get; private set; } = null!;

        public Webhooks.VapiWebhookTests.LogCapture Logs { get; } = new();

        public FakeTextSender Texts => _app!.Services.GetRequiredService<FakeTextSender>();

        public IOptOutStore OptOuts => _app!.Services.GetRequiredService<IOptOutStore>();

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:ToolBudgetMilliseconds", BudgetMilliseconds.ToString(CultureInfo.InvariantCulture));
                web.UseSetting("Messaging:Sender", FakeTextSender.SenderName);
                web.UseSetting("Notifications:SendTimeout", "00:00:00.500");
                web.UseSetting("Logging:LogLevel:Default", "Trace"); // capture every level
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
            });
            Client = _app.CreateClient();

            await InTenantAsync(async services =>
            {
                await services.GetRequiredService<Application.Telephony.IPhoneNumberStore>().AssignAsync(
                    new PhoneNumberAssignment(BusinessNumber, VapiTenantResolver.Provider, NumberId), TestContext.Current.CancellationToken);
                await services.GetRequiredService<IBusinessProfileStore>().SaveAsync(new BusinessProfile(
                    "Main Street Plumbing", "America/Chicago",
                    [.. Enum.GetValues<DayOfWeek>().Select(day => new BusinessHours(day, new TimeOnly(0, 0), new TimeOnly(23, 30)))],
                    "Springfield", ["62701"], "Thanks for calling. I'm an AI assistant.", "", "", ["plumbing"]), TestContext.Current.CancellationToken);
            });
        }

        public async Task InTenantAsync(Func<IServiceProvider, Task> action)
        {
            using var scope = _app!.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(TenantId);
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
