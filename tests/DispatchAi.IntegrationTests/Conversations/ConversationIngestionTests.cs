using System.Collections.Concurrent;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Conversations;
using DispatchAi.Infrastructure.Intake;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Conversations;

/// <summary>
/// conversation-history and voice-agent-integration specs: end-of-call reports stored once, outcome from recorded
/// facts, transcripts stored safely, missed indicators flagged, and the log entry free of personal data (tasks 8.1, 8.2).
/// </summary>
public sealed class ConversationIngestionTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly string Workflows = Path.Combine(AppContext.BaseDirectory, "workflows");

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Workflows, "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Workflows, "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Tenant(
        string Id, ConversationIngestionService Ingestion, DynamoConversationStore Conversations, DynamoIntakeSessionStore Sessions, ListLogger Log);

    private Tenant For(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var options = Options.Create(new DynamoDbOptions { TableName = fixture.TableName });
        var table = new TenantScopedTable(fixture.Client, context, options);
        var keys = new TenantKeys(context);
        var conversations = new DynamoConversationStore(table, new PlatformTable(fixture.Client, options), keys, context);
        var sessions = new DynamoIntakeSessionStore(table, keys, TimeProvider.System);
        var tradeConfigurations = new TradeConfigurationService(new DynamoTradeConfigurationStore(table, keys), Registry.Value);
        var log = new ListLogger();
        return new Tenant(tenantId, new ConversationIngestionService(conversations, sessions, tradeConfigurations, Rules.Value, context, log),
            conversations, sessions, log);
    }

    private static string NewTenant() => $"t-{Guid.NewGuid():N}";

    private static string NewCall() => $"call_{Guid.NewGuid():N}";

    private static EndOfCallReport Report(string callId, params TranscriptTurn[] turns) =>
        new(callId, "+15555550123", Start, Start.AddSeconds(184), "customer-ended-call", turns);

    private static TranscriptTurn Caller(string text, double at = 5) => new(Speaker.Caller, text, at);

    private static TranscriptTurn Assistant(string text, double at = 1) => new(Speaker.Assistant, text, at);

    private async Task<int> CountAsync(string prefix, string? sk = null)
    {
        var scan = await fixture.Client.ScanAsync(new ScanRequest { TableName = fixture.TableName }, Ct);
        return scan.Items.Count(i => i["PK"].S.StartsWith(prefix, StringComparison.Ordinal) && (sk is null || i["SK"].S.StartsWith(sk, StringComparison.Ordinal)));
    }

    // --- spec: "Report stored" ---

    [Fact]
    public async Task Report_is_stored_as_one_conversation_with_transcript_and_duration()
    {
        var tenant = For(NewTenant());
        var call = NewCall();
        TranscriptTurn[] turns = [Assistant("Thanks for calling, I'm an AI assistant.", 0.5), Caller("My kitchen tap is dripping.", 4.2)];

        var stored = await tenant.Ingestion.IngestAsync(Report(call, turns), Ct);

        var reread = await tenant.Conversations.GetAsync(stored.Id, Ct);
        Assert.Equal((call, 184.0, "customer-ended-call", "+15555550123"), (reread!.ProviderCallId, reread.DurationSeconds, reread.EndedReason, reread.CallerNumber));
        Assert.Equal(turns, await tenant.Conversations.GetTranscriptAsync(stored.Id, Ct));
        Assert.Equal(1, await CountAsync($"T#{tenant.Id}", "CONV#"));
    }

    // --- spec: "Duplicate report" ---

    [Fact]
    public async Task Duplicate_report_does_not_create_a_second_conversation()
    {
        var tenant = For(NewTenant());
        var call = NewCall();

        var first = await tenant.Ingestion.IngestAsync(Report(call, Caller("hello")), Ct);
        var second = await tenant.Ingestion.IngestAsync(Report(call, Caller("hello")), Ct);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await CountAsync($"T#{tenant.Id}", "CONV#"));
        Assert.Equal(1, await CountAsync($"CALL#{call}"));
    }

    [Fact]
    public async Task A_call_id_cannot_be_attached_to_a_second_tenant()
    {
        var call = NewCall();
        await For(NewTenant()).Ingestion.IngestAsync(Report(call, Caller("hello")), Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => For(NewTenant()).Ingestion.IngestAsync(Report(call, Caller("hello")), Ct));
    }

    // --- outcome (conversation-history spec) ---

    [Fact]
    public async Task Booking_during_the_call_makes_the_outcome_booked()
    {
        var tenant = For(NewTenant());
        var call = NewCall();
        var conversation = await tenant.Conversations.GetOrCreateAsync(call, Start, "+15555550123", Ct);
        await tenant.Conversations.SaveAsync(conversation with { AppointmentId = "appt-1" }, null, Ct); // as book_appointment will

        var stored = await tenant.Ingestion.IngestAsync(Report(call, Caller("Book me for Monday")), Ct);

        Assert.Equal(ConversationOutcome.Booked, stored.Outcome);
    }

    [Fact]
    public async Task Escalation_takes_precedence_over_a_flagged_lead()
    {
        var tenant = For(NewTenant());
        var call = NewCall();
        var conversation = await tenant.Conversations.GetOrCreateAsync(call, Start, "+15555550123", Ct);
        var escalated = IntakeEngine.Apply(new IntakeOfferings([.. Registry.Value.Latest], [.. Registry.Value.Latest]), Rules.Value,
            IntakeState.Empty, new IntakeUpdate("I smell gas near the furnace", [])).State;
        await tenant.Sessions.TrySaveAsync(conversation.Id, escalated, 0, Ct);
        await tenant.Conversations.SaveAsync(conversation with { LeadId = "lead-1" }, null, Ct);

        var stored = await tenant.Ingestion.IngestAsync(Report(call, Caller("I smell gas near the furnace")), Ct);

        Assert.Equal(ConversationOutcome.SafetyEscalated, stored.Outcome);
        Assert.Equal([SummaryBuilder.LifeSafetyFlag], stored.SafetyFlags); // escalated, so no separate review flag
    }

    [Fact]
    public async Task Lead_during_the_call_makes_the_outcome_lead_captured()
    {
        var tenant = For(NewTenant());
        var call = NewCall();
        var conversation = await tenant.Conversations.GetOrCreateAsync(call, Start, null, Ct);
        await tenant.Conversations.SaveAsync(conversation with { LeadId = "lead-7" }, null, Ct);

        Assert.Equal(ConversationOutcome.LeadCaptured, (await tenant.Ingestion.IngestAsync(Report(call, Caller("call me back")), Ct)).Outcome);
    }

    [Fact]
    public async Task Caller_who_spoke_without_booking_or_lead_is_info_only() =>
        Assert.Equal(ConversationOutcome.InfoOnly,
            (await For(NewTenant()).Ingestion.IngestAsync(Report(NewCall(), Assistant("Hi"), Caller("What are your hours?")), Ct)).Outcome);

    [Fact]
    public async Task Caller_who_hung_up_immediately_is_abandoned() =>
        // spec: "Caller hung up immediately" — no tool calls and no caller turns.
        Assert.Equal(ConversationOutcome.Abandoned,
            (await For(NewTenant()).Ingestion.IngestAsync(Report(NewCall(), Assistant("Thanks for calling.")), Ct)).Outcome);

    // --- spec: "Very long call" ---

    [Fact]
    public async Task Very_long_call_is_stored_truncated()
    {
        var tenant = For(NewTenant());
        var random = new Random(42);
        var turns = Enumerable.Range(0, 2000)
            .Select(i => Caller($"turn {i} " + new string([.. Enumerable.Range(0, 400).Select(_ => (char)('a' + random.Next(26)))]), i * 3))
            .ToArray();

        var stored = await tenant.Ingestion.IngestAsync(Report(NewCall(), turns), Ct);

        Assert.True(stored.TranscriptTruncated);
        Assert.True((await tenant.Conversations.GetAsync(stored.Id, Ct))!.TranscriptTruncated);
        var kept = await tenant.Conversations.GetTranscriptAsync(stored.Id, Ct);
        Assert.Equal(turns[^1], kept[^1]);
        Assert.True(kept.Count < turns.Length);
    }

    // --- spec: "Missed indicator flagged after the call" ---

    [Fact]
    public async Task Missed_indicator_is_flagged_for_safety_review()
    {
        var stored = await For(NewTenant()).Ingestion.IngestAsync(
            Report(NewCall(), Assistant("How can I help?"), Caller("there's smoke coming from the panel")), Ct);

        Assert.Contains(ConversationIngestionService.SafetyReviewFlag, stored.SafetyFlags);
        Assert.Equal(ConversationOutcome.InfoOnly, stored.Outcome);
    }

    [Fact]
    public async Task Safety_words_said_only_by_the_assistant_are_not_flagged() =>
        Assert.Empty((await For(NewTenant()).Ingestion.IngestAsync(
            Report(NewCall(), Assistant("If you ever see smoke or fire, call 911."), Caller("Thanks, just a dripping tap.")), Ct)).SafetyFlags);

    // --- the summary comes with the conversation ---

    [Fact]
    public async Task Intake_summary_is_stored_with_the_conversation()
    {
        var tenant = For(NewTenant());
        var call = NewCall();
        var conversation = await tenant.Conversations.GetOrCreateAsync(call, Start, null, Ct);
        var intake = IntakeEngine.Apply(new IntakeOfferings([.. Registry.Value.Latest], [.. Registry.Value.Latest]), Rules.Value, IntakeState.Empty,
            new IntakeUpdate(null, [new SubmittedAnswer("leak_location", AnswerValue.Of("under_sink"))], CategoryHint: "active_leak")).State;
        await tenant.Sessions.TrySaveAsync(conversation.Id, intake, 0, Ct);

        var stored = await tenant.Ingestion.IngestAsync(Report(call, Caller("leak under the sink")), Ct);

        Assert.Equal(("plumbing", "active_leak"), (stored.Summary!.Trade, stored.Summary.CategoryId));
        Assert.StartsWith("Customer reports active water leak", (await tenant.Conversations.GetAsync(stored.Id, Ct))!.Summary!.TechnicianSummary);
    }

    // --- smoother-call-turns task 3.2: turn timing (design S6) ---

    private static readonly CallLatency Timing = new(2, 1418, 1892, 334, 101, null, null);

    [Fact]
    public async Task Metrics_from_the_report_are_stored_on_the_call_and_logged_as_numbers()
    {
        var tenant = For(NewTenant());
        var call = NewCall();

        var stored = await tenant.Ingestion.IngestAsync(Report(call, Caller("Water from the ceiling!")) with { Latency = Timing }, Ct);

        Assert.Equal(Timing, stored.Latency);
        Assert.Equal(Timing, (await tenant.Conversations.GetAsync(stored.Id, Ct))!.Latency);
        var entry = Assert.Single(tenant.Log.Messages, m => m.Contains("Stored call", StringComparison.Ordinal));
        Assert.Contains("timing 2 replies, turn avg 1418 ms, slowest 1892 ms, transcriber 334 ms, endpointing 101 ms, model unknown, voice unknown", entry, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_report_without_metrics_is_stored_as_before()
    {
        var tenant = For(NewTenant());

        var stored = await tenant.Ingestion.IngestAsync(Report(NewCall(), Caller("Water from the ceiling!")), Ct);

        Assert.Null(stored.Latency);
        Assert.Equal(ConversationOutcome.InfoOnly, stored.Outcome);
        Assert.Contains(tenant.Log.Messages, m => m.Contains("timing not reported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_repeated_report_without_metrics_keeps_the_stored_timing()
    {
        var tenant = For(NewTenant());
        var call = NewCall();
        await tenant.Ingestion.IngestAsync(Report(call, Caller("Water from the ceiling!")) with { Latency = Timing }, Ct);

        var again = await tenant.Ingestion.IngestAsync(Report(call, Caller("Water from the ceiling!")), Ct);

        Assert.Equal(Timing, again.Latency);
    }

    // --- task 8.2, spec: "Logging a stored call" ---

    [Fact]
    public async Task Log_entry_has_call_id_tenant_and_outcome_but_no_transcript_or_unmasked_phone()
    {
        var tenant = For(NewTenant());
        var call = NewCall();

        await tenant.Ingestion.IngestAsync(Report(call,
            Caller("Hi, I'm Pat Example at 12 Elm Street, my number is 555 555 0123 and the basement is flooding")), Ct);

        var entry = Assert.Single(tenant.Log.Messages, m => m.Contains("Stored call", StringComparison.Ordinal));
        Assert.Contains(call, entry);
        Assert.Contains(tenant.Id, entry);
        Assert.Contains("InfoOnly", entry);
        Assert.Contains("***0123", entry);

        var everything = string.Join("\n", tenant.Log.Messages);
        Assert.DoesNotContain("+15555550123", everything);
        Assert.DoesNotContain("5555550123", everything);
        Assert.DoesNotContain("555 555 0123", everything);
        Assert.DoesNotContain("Pat Example", everything);
        Assert.DoesNotContain("Elm Street", everything);
        Assert.DoesNotContain("basement is flooding", everything);
    }

    private sealed class ListLogger : ILogger<ConversationIngestionService>
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _messages.Enqueue(formatter(state, exception));
    }
}
