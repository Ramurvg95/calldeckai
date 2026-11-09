using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Api.Webhooks;
using DispatchAi.Application.Calendar;
using DispatchAi.Application.Profiles;
using DispatchAi.Application.Tenancy;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Telephony;
using DispatchAi.Infrastructure.Calendar;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Scheduling;
using DispatchAi.Infrastructure.Telephony;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Calendar;

/// <summary>
/// Calendar tasks 2.2 and 3.2–3.4 as whole calls through the real webhook, on DynamoDB Local with the fake calendar
/// (<c>Calendar:Provider = fake</c>). Tenant A has a connected calendar; tenant B has none. Tool budget: 1 s.
/// </summary>
public sealed class CalendarToolFlowTests(CalendarToolFlowTests.Host host) : IClassFixture<CalendarToolFlowTests.Host>, IDisposable
{
    private const string Secret = "calendar-flow-test-secret-1c4e";
    private const string FixtureNumberId = "bafddeb0-34b2-4521-b1cc-e4f35b91a8ac";
    private const string Address = "1 Main Street, Springfield 62701";

    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures", "vapi");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeCalendarProvider Calendar => host.Calendar;

    public void Dispose() => Calendar.Reset();

    // --- task 2.2: availability through the tool ---

    [Fact]
    public async Task A_busy_calendar_event_blocks_the_offered_times()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        var first = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];
        var firstStart = SlotStart(first);
        Calendar.AddEvent("primary", "owner-" + Guid.NewGuid().ToString("N"), new CalendarEvent(firstStart, firstStart.AddHours(2), "Owner busy", "", ""));

        var again = await ToolAsync(host.NumberA, call, "check_availability", "{}");

        Assert.DoesNotContain(again.GetProperty("slots").EnumerateArray(), s => SlotStart(s) < firstStart.AddHours(2) && SlotStart(s).AddHours(2) > firstStart);
    }

    [Fact]
    public async Task An_escalated_call_is_refused_without_any_calendar_request()
    {
        var call = NewCallId();
        await ToolAsync(host.NumberA, call, "intake_update", """{ "statement": "there are sparks coming out of the outlet" }""");
        var before = Calendar.Requests;

        var availability = await ToolAsync(host.NumberA, call, "check_availability", "{}");
        var booking = await ToolAsync(host.NumberA, call, "book_appointment", $$"""{ "slotId": "slot_1924000000", "name": "Pat Tester", "address": "{{Address}}" }""");

        Assert.Equal(("safety", "safety"), (availability.GetProperty("action").GetString(), booking.GetProperty("action").GetString()));
        Assert.Equal(before, Calendar.Requests);
    }

    [Fact]
    public async Task Another_tenants_calendar_is_never_used()
    {
        var call = await CompletedLeakAsync(host.NumberB);
        var before = Calendar.Requests;

        var slots = await ToolAsync(host.NumberB, call, "check_availability", "{}");
        var booked = await ToolAsync(host.NumberB, call, "book_appointment", BookArguments(slots.GetProperty("slots")[0]));

        Assert.Equal("booked", booked.GetProperty("action").GetString());
        Assert.Equal(before, Calendar.Requests);
        Assert.Empty(Calendar.Events("primary"));
    }

    // --- task 3.2: booking through the tool ---

    [Fact]
    public async Task A_booking_puts_one_event_in_the_calendar()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];

        var booked = await ToolAsync(host.NumberA, call, "book_appointment", BookArguments(slot));

        Assert.Equal("booked", booked.GetProperty("action").GetString());
        var calendarEvent = Assert.Single(Calendar.Events("primary")).Value;
        Assert.Equal((SlotStart(slot), Address), (calendarEvent.StartUtc, calendarEvent.Location));
        Assert.StartsWith("Active water leak: Pat Tester", calendarEvent.Summary, StringComparison.Ordinal);
        Assert.Contains("Customer reports active water leak", calendarEvent.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_calendar_write_books_nothing_and_offers_a_callback()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];
        Calendar.FailingWrites = true;

        var entry = await ToolEntryAsync(host.NumberA, call, "book_appointment", BookArguments(slot));

        Assert.Contains("Do not say it is booked", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("capture_lead", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(0, await AppointmentsAsync(host.TenantA, SlotStart(slot)));
    }

    // --- task 3.3: races and duplicate deliveries ---

    [Fact]
    public async Task Concurrent_bookings_for_the_same_slot_give_one_booking_and_one_event()
    {
        var calls = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CompletedLeakAsync(host.NumberA)));
        var slot = (await ToolAsync(host.NumberA, calls[0], "check_availability", "{}")).GetProperty("slots")[0];

        var results = await Task.WhenAll(calls.Select(c => ToolAsync(host.NumberA, c, "book_appointment", BookArguments(slot))));

        Assert.Equal(1, results.Count(r => r.GetProperty("action").GetString() == "booked"));
        Assert.Single(Calendar.Events("primary"), e => e.Value.StartUtc == SlotStart(slot));
        Assert.Equal(1, await AppointmentsAsync(host.TenantA, SlotStart(slot)));
    }

    [Fact]
    public async Task A_duplicate_delivery_repeats_the_confirmation_with_one_event()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];

        var first = await ToolEntryAsync(host.NumberA, call, "book_appointment", BookArguments(slot), toolCallId: "tc9-" + call);
        var again = await ToolEntryAsync(host.NumberA, call, "book_appointment", BookArguments(slot), toolCallId: "tc9-" + call);

        Assert.Equal(first.GetProperty("result").GetString(), again.GetProperty("result").GetString());
        Assert.Single(Calendar.Events("primary"));
    }

    // --- task 3.4: an unavailable calendar, within the budget ---

    [Theory]
    [InlineData("slow")]
    [InlineData("failing")]
    public async Task An_unavailable_calendar_answers_in_time_with_a_callback_suggestion(string mode)
    {
        var call = await CompletedLeakAsync(host.NumberA);
        if (mode == "slow")
        {
            Calendar.Delay = TimeSpan.FromSeconds(10);
        }
        else
        {
            Calendar.Failing = true;
        }

        var timer = Stopwatch.StartNew();
        var entry = await ToolEntryAsync(host.NumberA, call, "check_availability", "{}");
        timer.Stop();

        Assert.Contains("offer to take a callback request with capture_lead", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.True(timer.Elapsed < TimeSpan.FromMilliseconds(Host.BudgetMilliseconds * 2), $"Answered after {timer.Elapsed.TotalMilliseconds:F0} ms.");
    }

    [Fact]
    public async Task A_slow_calendar_during_booking_leaves_no_appointment()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];
        Calendar.Delay = TimeSpan.FromMilliseconds(600); // the re-check fits the 1 s budget; the write does not

        var entry = await ToolEntryAsync(host.NumberA, call, "book_appointment", BookArguments(slot));

        Assert.Contains("Do not say it is booked", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        // The cleanup finishes after the answer: wait for it.
        for (var i = 0; i < 50 && await AppointmentsAsync(host.TenantA, SlotStart(slot)) > 0; i++)
        {
            await Task.Delay(100, Ct);
        }

        Assert.Equal(0, await AppointmentsAsync(host.TenantA, SlotStart(slot)));
    }

    [Fact]
    public async Task Rejected_credentials_offer_a_callback_and_mark_the_connection()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        Calendar.RejectingCredentials = true;

        var entry = await ToolEntryAsync(host.NumberA, call, "check_availability", "{}");

        Assert.Contains("capture_lead", entry.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(CalendarStatus.ReconnectNeeded, (await host.ConnectionAsync())!.Status);
        await host.ConnectAsync(); // restore for the other tests
    }

    // --- task 4.4: logs carry no credentials or caller details ---

    [Fact]
    public async Task A_calendar_booking_logs_no_credentials_or_caller_details()
    {
        var call = await CompletedLeakAsync(host.NumberA);
        var slot = (await ToolAsync(host.NumberA, call, "check_availability", "{}")).GetProperty("slots")[0];
        Assert.Equal("booked", (await ToolAsync(host.NumberA, call, "book_appointment", BookArguments(slot))).GetProperty("action").GetString());
        Calendar.FailingWrites = true; // and a failing one, which logs an error
        var second = await CompletedLeakAsync(host.NumberA);
        await ToolEntryAsync(host.NumberA, second, "book_appointment", BookArguments((await ToolAsync(host.NumberA, second, "check_availability", "{}")).GetProperty("slots")[0]));

        var logs = host.Logs.Messages.ToList();
        Assert.Contains(logs, l => l.Contains("Tool book_appointment on call", StringComparison.Ordinal)); // the calls were logged
        Assert.All(["fake-refresh", "Pat Tester", "5555550123", "0123", "1 Main Street", "Active water leak: Pat"], secret =>
            Assert.DoesNotContain(logs, l => l.Contains(secret, StringComparison.Ordinal)));
    }

    // --- helpers ---

    private static string NewCallId() => Guid.NewGuid().ToString();

    private static DateTimeOffset SlotStart(JsonElement slot) =>
        DateTimeOffset.FromUnixTimeSeconds(long.Parse(slot.GetProperty("slotId").GetString()!["slot_".Length..], System.Globalization.CultureInfo.InvariantCulture));

    private static string BookArguments(JsonElement slot) =>
        $$"""{ "slotId": "{{slot.GetProperty("slotId").GetString()}}", "name": "Pat Tester", "address": "{{Address}}" }""";

    private async Task<string> CompletedLeakAsync(string numberId)
    {
        var call = NewCallId();
        await ToolAsync(numberId, call, "intake_update", """{ "statement": "Hi, I have a leak in my kitchen ceiling." }""");
        var done = await ToolAsync(numberId, call, "intake_update", """
            { "statement": "from the ceiling, dripping steadily, nothing electrical near it, started an hour ago",
              "answers": [ { "questionId": "leak_location", "value": "ceiling" }, { "questionId": "water_flowing_now", "value": true },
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
        var body = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureRoot, "tool-call-and-end-call", "0003-tool-calls.json")))!;
        var fixtureCallId = body["message"]!["call"]!["id"]!.GetValue<string>();
        body = JsonNode.Parse(body.ToJsonString().Replace(FixtureNumberId, numberId, StringComparison.Ordinal).Replace(fixtureCallId, callId, StringComparison.Ordinal))!;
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

    /// <summary>The tenant's appointments starting at <paramref name="start"/>.</summary>
    private async Task<int> AppointmentsAsync(string tenantId, DateTimeOffset start)
    {
        var page = await host.Table.Client.QueryAsync(new QueryRequest
        {
            TableName = host.Table.TableName,
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :appt)",
            ExpressionAttributeValues = new() { [":pk"] = new() { S = "T#" + tenantId }, [":appt"] = new() { S = DynamoScheduleStore.AppointmentPrefix } },
            ConsistentRead = true,
        }, Ct);
        var startText = start.UtcDateTime.ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return page.Items.Count(i => i["Data"].S.Contains(startText, StringComparison.Ordinal));
    }

    /// <summary>Two tenants, each with a number and a profile open every day; tenant A's fake calendar is connected.</summary>
    public sealed class Host : IAsyncLifetime
    {
        public const int BudgetMilliseconds = 1000;

        private readonly WebApplicationFactory<Program> _root = new();
        private WebApplicationFactory<Program>? _app;

        public DynamoDbTableFixture Table { get; } = new();

        public string TenantA { get; } = $"tenant-{Guid.NewGuid():N}";

        public string TenantB { get; } = $"tenant-{Guid.NewGuid():N}";

        public string NumberA { get; } = Guid.NewGuid().ToString();

        public string NumberB { get; } = Guid.NewGuid().ToString();

        public HttpClient Client { get; private set; } = null!;

        public Webhooks.VapiWebhookTests.LogCapture Logs { get; } = new();

        public FakeCalendarProvider Calendar => _app!.Services.GetRequiredService<FakeCalendarProvider>();

        public async ValueTask InitializeAsync()
        {
            await Table.InitializeAsync();
            _app = _root.WithWebHostBuilder(web =>
            {
                web.UseSetting("Vapi:WebhookSecret", Secret);
                web.UseSetting("Vapi:ToolBudgetMilliseconds", BudgetMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                web.UseSetting("Calendar:Provider", FakeCalendarProvider.ProviderName);
                web.UseSetting("Logging:LogLevel:Default", "Trace"); // capture every level: a leak at Debug is still a leak
                web.UseSetting("DynamoDb:ServiceUrl", Table.ServiceUrl);
                web.UseSetting("DynamoDb:TableName", Table.TableName);
                web.ConfigureLogging(logging => logging.AddProvider(Logs).SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace));
            });
            Client = _app.CreateClient();

            foreach (var (tenant, number) in new[] { (TenantA, NumberA), (TenantB, NumberB) })
            {
                await InTenantAsync(tenant, async services =>
                {
                    await services.GetRequiredService<Application.Telephony.IPhoneNumberStore>().AssignAsync(
                        new PhoneNumberAssignment("+1217" + Random.Shared.Next(2_000_000, 9_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture), VapiTenantResolver.Provider, number),
                        TestContext.Current.CancellationToken);
                    await services.GetRequiredService<IBusinessProfileStore>().SaveAsync(new BusinessProfile(
                        "Main Street Plumbing", "America/Chicago",
                        [.. Enum.GetValues<DayOfWeek>().Select(day => new BusinessHours(day, new TimeOnly(0, 0), new TimeOnly(23, 30)))],
                        "Springfield", ["62701"], "Thanks for calling. I'm an AI assistant.", "", "", ["plumbing"]), TestContext.Current.CancellationToken);
                });
            }

            await ConnectAsync();
        }

        /// <summary>Connects tenant A's fake calendar (again).</summary>
        public Task ConnectAsync() => InTenantAsync(TenantA, services => services.GetRequiredService<ICalendarConnectionStore>().SaveAsync(
            new CalendarConnection(FakeCalendarProvider.ProviderName, "primary", "Business", CalendarStatus.Connected, "fake-refresh", DateTimeOffset.UtcNow),
            TestContext.Current.CancellationToken));

        public async Task<CalendarConnection?> ConnectionAsync()
        {
            CalendarConnection? connection = null;
            await InTenantAsync(TenantA, async services => connection = await services.GetRequiredService<ICalendarConnectionStore>().GetAsync(TestContext.Current.CancellationToken));
            return connection;
        }

        private async Task InTenantAsync(string tenantId, Func<IServiceProvider, Task> action)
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
