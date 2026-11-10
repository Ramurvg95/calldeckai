using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Notifications;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Telephony.Vapi;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DispatchAi.IntegrationTests.Transfers;

/// <summary>
/// Live-transfer tasks 2.1 and 2.2 as whole calls through the real webhook, with a stub for Vapi's control URL. Tenant
/// A takes transfers all day; B has no transfer number; C has transfer hours that never apply. Tool budget: 2 s.
/// </summary>
public sealed class TransferFlowTests(TransferFlowTests.Host host) : IClassFixture<TransferFlowTests.Host>, IDisposable
{
    private const string Secret = "transfer-flow-test-secret-91b3";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string FixtureControlUrl = "https://redacted.example.invalid/";
    private const string TransferNumber = "+12175550199";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi", "tool-call-and-end-call");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ControlStub Control => host.Control;

    public void Dispose()
    {
        Control.Reset();
        host.Email.Reset();
    }

    [Fact]
    public async Task Transfer_during_business_hours_posts_one_transfer_to_the_configured_number()
    {
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "my kitchen drain is clogged" }""");

        var reply = await ToolAsync(host.NumberA, call, "transfer_to_person", "{}");

        Assert.Equal("transferring", reply.GetProperty("action").GetString());
        var posted = Assert.Single(Control.Requests);
        Assert.Equal(FixtureControlUrl, posted.Url);
        Assert.Equal("transfer", posted.Body["type"]!.GetValue<string>());
        Assert.Equal(("number", TransferNumber), (posted.Body["destination"]!["type"]!.GetValue<string>(), posted.Body["destination"]!["number"]!.GetValue<string>()));
        Assert.False(string.IsNullOrWhiteSpace(posted.Body["content"]!.GetValue<string>()));

        // X3: a callback lead and the business's alert exist.
        var conversation = await ConversationAsync(host.TenantA, call);
        Assert.Equal(TransferStatus.Transferring, conversation.Transfer!.Status);
        var lead = await LeadAsync(host.TenantA, conversation.LeadId!);
        Assert.Equal(("+15555550123", "Caller asked to speak to a person (transfer requested)."), (lead.Phone, lead.Description));
        var email = Assert.Single(host.Email.Sent, e => e.Body.Contains(conversation.Id, StringComparison.Ordinal));
        Assert.StartsWith("[TRANSFER] Caller asked for a person", email.Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outside_transfer_hours_offers_a_callback_and_makes_no_transfer()
    {
        var call = NewCallId();

        var reply = await ToolAsync(host.NumberC, call, "transfer_to_person", "{}");

        Assert.Equal("no_transfer", reply.GetProperty("action").GetString());
        Assert.Contains("offer a callback with capture_lead", reply.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Empty(Control.Requests);
        Assert.Equal((TransferStatus.Refused, "outside_hours"), Transfer(await ConversationAsync(host.TenantC, call)));
    }

    [Fact]
    public async Task No_transfer_number_configured_offers_a_callback()
    {
        var call = NewCallId();

        var reply = await ToolAsync(host.NumberB, call, "transfer_to_person", "{}");

        Assert.Equal("no_transfer", reply.GetProperty("action").GetString());
        Assert.Empty(Control.Requests);
        Assert.Equal((TransferStatus.Refused, "no_transfer_number"), Transfer(await ConversationAsync(host.TenantB, call)));
    }

    [Fact]
    public async Task Safety_escalated_call_is_not_transferred_and_gets_the_script()
    {
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "I smell gas in the kitchen" }""");

        var reply = await ToolAsync(host.NumberA, call, "transfer_to_person", "{}");

        Assert.Equal("safety", reply.GetProperty("action").GetString());
        Assert.Contains("gas", reply.GetProperty("script").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Control.Requests);
        Assert.Null((await ConversationAsync(host.TenantA, call)).Transfer);
    }

    [Fact]
    public async Task Destination_in_tool_arguments_is_ignored()
    {
        var reply = await ToolAsync(host.NumberA, NewCallId(), "transfer_to_person",
            """{ "number": "+19995550000", "destination": { "type": "number", "number": "+19995550000" }, "phone": "+19995550000" }""");

        Assert.Equal("transferring", reply.GetProperty("action").GetString());
        Assert.Equal(TransferNumber, Assert.Single(Control.Requests).Body["destination"]!["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Duplicate_delivery_transfers_once_and_a_second_request_is_refused()
    {
        var call = NewCallId();
        var first = await ToolEntryAsync(host.NumberA, call, "transfer_to_person", "{}", toolCallId: "tc-x-" + call);
        var again = await ToolEntryAsync(host.NumberA, call, "transfer_to_person", "{}", toolCallId: "tc-x-" + call);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ToolEntryAsync(host.NumberA, call, "transfer_to_person", "{}")));

        Assert.Single(Control.Requests);
        Assert.Equal(first.GetProperty("result").GetString(), again.GetProperty("result").GetString());
        Assert.All(concurrent, entry => Assert.Contains("already tried", entry.GetProperty("result").GetString(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("error")]
    [InlineData("slow")]
    public async Task Voice_platform_refusing_the_transfer_answers_200_with_a_callback_error_in_time(string mode)
    {
        if (mode == "slow")
        {
            Control.Delay = TimeSpan.FromSeconds(30);
        }
        else
        {
            Control.Status = HttpStatusCode.InternalServerError;
        }

        var call = NewCallId();
        var timer = Stopwatch.StartNew();
        var entry = await ToolEntryAsync(host.NumberA, call, "transfer_to_person", "{}");
        timer.Stop();

        Assert.Contains("will call back", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(Host.BudgetMilliseconds), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
        var conversation = await ConversationAsync(host.TenantA, call);
        Assert.Equal((TransferStatus.Failed, "platform_failed"), Transfer(conversation));
        Assert.NotNull(conversation.LeadId); // the callback exists anyway
    }

    [Theory]
    [InlineData("https://attacker.example.com/control")]
    [InlineData("http://redacted.example.invalid/")]
    [InlineData("https://redacted.example.invalid.attacker.example.com/")]
    [InlineData(null)]
    public async Task A_control_url_outside_the_voice_platform_is_never_called(string? controlUrl)
    {
        var call = NewCallId();

        var entry = await ToolEntryAsync(host.NumberA, call, "transfer_to_person", "{}", controlUrl: controlUrl ?? "");

        Assert.True(entry.TryGetProperty("error", out _));
        Assert.Empty(Control.Requests);
        Assert.Equal((TransferStatus.Failed, "no_control_url"), Transfer(await ConversationAsync(host.TenantA, call)));
    }

    [Fact]
    public async Task The_control_url_and_numbers_never_appear_in_a_log()
    {
        var before = host.Logs.Messages.Count;
        await ToolAsync(host.NumberA, NewCallId(), "transfer_to_person", "{}");
        Control.Status = HttpStatusCode.InternalServerError;
        await ToolEntryAsync(host.NumberA, NewCallId(), "transfer_to_person", "{}");

        var logs = host.Logs.Messages.Skip(before).ToList();
        Assert.Contains(logs, l => l.Contains("Transfer on call", StringComparison.Ordinal) && l.Contains("transferring", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("Transfer on call", StringComparison.Ordinal) && l.Contains("platform_failed", StringComparison.Ordinal));
        Assert.All(["redacted.example.invalid", "controlUrl", TransferNumber, "5555550123"], secret =>
            Assert.DoesNotContain(logs, l => l.Contains(secret, StringComparison.Ordinal)));
    }

    // call-flow-fixes task 1.2: a callback request after a transfer updates the transfer's lead.
    [Fact]
    public async Task A_callback_request_after_a_transfer_updates_its_lead_and_keeps_the_note()
    {
        var call = NewCallId();
        Control.Status = HttpStatusCode.InternalServerError; // the transfer fails: the assistant takes a callback
        await ToolEntryAsync(host.NumberA, call, "transfer_to_person", "{}");

        await ToolAsync(host.NumberA, call, "capture_lead", """{ "name": "Pat Tester" }""");

        var conversation = await ConversationAsync(host.TenantA, call);
        var lead = await LeadAsync(host.TenantA, conversation.LeadId!);
        Assert.Equal(("Pat Tester", "Caller asked to speak to a person (transfer requested)."), (lead.Name, lead.Description));
    }

    // --- task 3.1: the outcome from the end-of-call report ---

    [Fact]
    public async Task Transfer_not_answered_leaves_the_callback_lead_and_shows_not_completed()
    {
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "transfer_to_person", "{}");

        await ReportAsync(host.NumberA, call, "call.forwarding.no-answer");

        var conversation = await ConversationAsync(host.TenantA, call);
        Assert.Equal((TransferStatus.NotAnswered, "no_answer"), Transfer(conversation));
        Assert.Equal("Caller asked to speak to a person (transfer requested).", (await LeadAsync(host.TenantA, conversation.LeadId!)).Description);
        Assert.Equal(ConversationOutcome.LeadCaptured, conversation.Outcome);
        Assert.Single(host.Email.Sent, e => e.Body.Contains(conversation.Id, StringComparison.Ordinal)); // not sent again at the end
    }

    [Fact]
    public async Task A_forwarded_call_stays_transferred()
    {
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "transfer_to_person", "{}");

        await ReportAsync(host.NumberA, call, "assistant-forwarded-call");

        Assert.Equal((TransferStatus.Transferring, null), Transfer(await ConversationAsync(host.TenantA, call)));
    }

    // --- helpers ---

    private async Task ReportAsync(string numberId, string callId, string endedReason)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(FixtureRoot, "0005-end-of-call-report.json"), Ct);
        var fixtureCallId = JsonNode.Parse(text)!["message"]!["call"]!["id"]!.GetValue<string>();
        var body = JsonNode.Parse(text.Replace(FixtureNumberId, numberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
        body["message"]!["endedReason"] = endedReason;
        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string NewCallId() => Guid.NewGuid().ToString();

    private static (TransferStatus, string?) Transfer(Conversation conversation) => (conversation.Transfer!.Status, conversation.Transfer.Reason);

    private async Task<JsonElement> ToolAsync(string numberId, string callId, string tool, string arguments)
    {
        var entry = await ToolEntryAsync(numberId, callId, tool, arguments);
        Assert.False(entry.TryGetProperty("error", out var error), $"{tool}: {error}");
        return JsonDocument.Parse(entry.GetProperty("result").GetString()!).RootElement.Clone();
    }

    private async Task<JsonElement> ToolEntryAsync(string numberId, string callId, string tool, string arguments, string? toolCallId = null, string? controlUrl = null)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(FixtureRoot, "0003-tool-calls.json"), Ct);
        var fixtureCallId = JsonNode.Parse(text)!["message"]!["call"]!["id"]!.GetValue<string>();
        var body = JsonNode.Parse(text.Replace(FixtureNumberId, numberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
        if (controlUrl is not null)
        {
            if (controlUrl.Length == 0)
            {
                body["message"]!["call"]!.AsObject().Remove("monitor");
            }
            else
            {
                body["message"]!["call"]!["monitor"]!["controlUrl"] = controlUrl;
            }
        }

        body["message"]!["toolCallList"] = new JsonArray(new JsonObject
        {
            ["id"] = toolCallId ?? "tc-" + Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(arguments) },
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, VapiWebhookEndpoint.Path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add(VapiWebhookOptions.SecretHeaderName, Secret);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("results")[0].Clone();
    }

    private async Task<Conversation> ConversationAsync(string tenantId, string callId)
    {
        var claim = (await host.Table.Client.GetItemAsync(new GetItemRequest
        {
            TableName = host.Table.TableName,
            Key = new() { [DispatchTable.PartitionKey] = new() { S = PlatformTable.CallPrefix + callId }, [DispatchTable.SortKey] = new() { S = "CALL" } },
            ConsistentRead = true,
        }, Ct)).Item;
        Conversation? conversation = null;
        await host.InTenantAsync(tenantId, async s => conversation = await s.GetRequiredService<IConversationStore>().GetAsync(claim["ConversationId"].S, Ct));
        return conversation!;
    }

    private async Task<Lead> LeadAsync(string tenantId, string leadId)
    {
        Lead? lead = null;
        await host.InTenantAsync(tenantId, async s => lead = await s.GetRequiredService<ILeadStore>().GetAsync(leadId, Ct));
        return lead!;
    }

    /// <summary>Vapi's control endpoint: records every request; can fail or be slow.</summary>
    public sealed class ControlStub : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(string Url, JsonNode Body)> _requests = new();

        public IReadOnlyList<(string Url, JsonNode Body)> Requests => [.. _requests];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public TimeSpan Delay { get; set; }

        public void Reset()
        {
            _requests.Clear();
            Status = HttpStatusCode.OK;
            Delay = TimeSpan.Zero;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue((request.RequestUri!.ToString(), JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!));
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return new HttpResponseMessage(Status);
        }
    }

    public sealed class Host : IAsyncLifetime
    {
        public const int BudgetMilliseconds = 2000;

        private static readonly IReadOnlyList<BusinessHours> AllDay =
            [.. Enum.GetValues<DayOfWeek>().Select(day => new BusinessHours(day, new TimeOnly(0, 0), new TimeOnly(23, 59, 59, 999)))];

        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public ControlStub Control { get; } = new();

        public string TenantA { get; } = $"tenant-{Guid.NewGuid():N}";

        public string TenantB { get; } = $"tenant-{Guid.NewGuid():N}";

        public string TenantC { get; } = $"tenant-{Guid.NewGuid():N}";

        public string NumberA { get; } = Guid.NewGuid().ToString();

        public string NumberB { get; } = Guid.NewGuid().ToString();

        public string NumberC { get; } = Guid.NewGuid().ToString();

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
                web.UseSetting("Vapi:ControlUrlHostSuffix", "redacted.example.invalid"); // the fixtures' sanitised host
                web.UseSetting("Notifications:Sender", FakeEmailSender.SenderName);
                web.UseSetting("Notifications:SendTimeout", "00:00:00.300");
                web.UseSetting("Logging:LogLevel:Default", "Trace"); // capture every level
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
                web.ConfigureTestServices(services => services.AddHttpClient<VapiCallControl>().ConfigurePrimaryHttpMessageHandler(() => Control));
            });
            Client = _app.CreateClient();

            foreach (var (tenant, number, transferNumber, transferHours) in new (string, string, string?, IReadOnlyList<BusinessHours>?)[]
            {
                (TenantA, NumberA, TransferNumber, null),
                (TenantB, NumberB, null, null),
                (TenantC, NumberC, TransferNumber, []),
            })
            {
                await InTenantAsync(tenant, async services =>
                {
                    await services.GetRequiredService<Application.Telephony.IPhoneNumberStore>().AssignAsync(
                        new PhoneNumberAssignment("+1217" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture), VapiTenantResolver.Provider, number),
                        TestContext.Current.CancellationToken);
                    await services.GetRequiredService<IBusinessProfileStore>().SaveAsync(new BusinessProfile(
                        "Main Street Plumbing", "America/Chicago", AllDay, "Springfield", ["62701"], "Thanks for calling.", "", "", ["plumbing"])
                    {
                        NotificationEmails = ["owner@example.com"],
                        TransferNumber = transferNumber,
                        TransferHours = transferHours,
                    }, TestContext.Current.CancellationToken);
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
            Control.Dispose();
        }
    }
}
