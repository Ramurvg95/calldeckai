using DispatchAi.Application.Intake;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Intake;
using DispatchAi.Infrastructure.Persistence;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;
using DispatchAi.IntegrationTests.Persistence;
using Microsoft.Extensions.Options;

namespace DispatchAi.IntegrationTests.Intake;

/// <summary>trade-intake spec: "Intake state is stored per call and safe under concurrent updates" (AP12).</summary>
public sealed class IntakeSessionStoreTests(DynamoDbTableFixture fixture) : IClassFixture<DynamoDbTableFixture>
{
    private static readonly string Workflows = Path.Combine(AppContext.BaseDirectory, "workflows");

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Workflows, "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Workflows, "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IntakeOfferings Offerings => new([.. Registry.Value.Latest], [.. Registry.Value.Latest]);

    private (IntakeSessionService Service, DynamoIntakeSessionStore Store) For(string tenantId)
    {
        var context = new TenantContext();
        context.Set(tenantId);
        var table = new TenantScopedTable(fixture.Client, context, Options.Create(new DynamoDbOptions { TableName = fixture.TableName }));
        var store = new DynamoIntakeSessionStore(table, new TenantKeys(context), TimeProvider.System);
        return (new IntakeSessionService(store), store);
    }

    private static Func<IntakeState, (IntakeState, IntakeResult)> Engine(string? category, params SubmittedAnswer[] answers) =>
        state => IntakeEngine.Apply(Offerings, Rules.Value, state, new IntakeUpdate(null, answers, CategoryHint: category));

    private static SubmittedAnswer A(string question, object value, bool uncertain = false) =>
        new(question, value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)value), uncertain);

    private static string NewConversation() => $"conv-{Guid.NewGuid():N}";

    // --- spec: "Concurrent updates" ---

    [Fact]
    public async Task Concurrent_update_that_loses_the_race_is_reapplied_and_both_answers_are_kept()
    {
        var (service, store) = For("tenant-concurrent");
        var conversation = NewConversation();
        await service.UpdateAsync(conversation, Engine("active_leak"), Ct);

        // Deterministic interleaving: update B runs to completion while update A is between its read and its write,
        // so A's first save must conflict.
        var applyCountA = 0;
        var (_, _) = await service.UpdateAsync(conversation, state =>
        {
            if (++applyCountA == 1)
            {
                service.UpdateAsync(conversation, Engine(null, A("water_flowing_now", true)), Ct).GetAwaiter().GetResult();
            }

            return Engine(null, A("leak_location", "ceiling"))(state);
        }, Ct);

        Assert.Equal(2, applyCountA); // conflicted once, then re-applied on the fresh state
        var stored = (await store.GetAsync(conversation, Ct))!;
        Assert.Equal(AnswerValue.Of("ceiling"), stored.State.Answers["leak_location"].Value);
        Assert.Equal(AnswerValue.Of(true), stored.State.Answers["water_flowing_now"].Value);
        Assert.Equal(3, stored.Version);
    }

    [Fact]
    public async Task Parallel_updates_with_different_answers_all_end_up_stored()
    {
        var (service, store) = For("tenant-parallel");

        for (var round = 0; round < 10; round++)
        {
            var conversation = NewConversation();
            await service.UpdateAsync(conversation, Engine("active_leak"), Ct);

            await Task.WhenAll(
                Task.Run(() => service.UpdateAsync(conversation, Engine(null, A("leak_location", "ceiling")), Ct), Ct),
                Task.Run(() => service.UpdateAsync(conversation, Engine(null, A("started_when", "this morning")), Ct), Ct));

            var state = (await store.GetAsync(conversation, Ct))!.State;
            Assert.True(state.Answers.ContainsKey("leak_location"), $"round {round}");
            Assert.True(state.Answers.ContainsKey("started_when"), $"round {round}");
        }
    }

    // --- the store ---

    [Fact]
    public async Task Session_round_trips_every_part_of_the_state()
    {
        var (service, store) = For("tenant-roundtrip-intake");
        var conversation = NewConversation();

        await service.UpdateAsync(conversation, Engine("active_leak",
            A("leak_location", "ceiling"), A("water_flowing_now", false), new SubmittedAnswer("started_when", null, Uncertain: true)), Ct);
        await service.UpdateAsync(conversation, Engine(null, A("water_flowing_now", true)), Ct); // contradiction: pending clarification

        var stored = (await store.GetAsync(conversation, Ct))!.State;
        Assert.Equal(("plumbing", 1, "active_leak"), (stored.Trade, stored.DefinitionVersion, stored.CategoryId));
        Assert.Equal(Answer.Certain(AnswerValue.Of("ceiling")), stored.Answers["leak_location"]);
        Assert.Equal(Answer.Certain(AnswerValue.Of(false)), stored.Answers["water_flowing_now"]);
        Assert.Equal(Answer.Uncertain(), stored.Answers["started_when"]);
        Assert.Equal(["water_flowing_now"], stored.PendingClarifications);
    }

    [Fact]
    public async Task Escalation_is_stored_with_the_session()
    {
        var (service, store) = For("tenant-escalated-intake");
        var conversation = NewConversation();

        await service.UpdateAsync(conversation, state =>
            IntakeEngine.Apply(Offerings, Rules.Value, state, new IntakeUpdate("I smell gas", [])), Ct);

        Assert.Equal("gas_odor", (await store.GetAsync(conversation, Ct))!.State.EscalatedRuleId);
    }

    [Fact]
    public async Task Save_with_a_stale_version_writes_nothing()
    {
        var (_, store) = For("tenant-stale");
        var conversation = NewConversation();
        var first = IntakeState.Empty with { Trade = "first" };
        Assert.True(await store.TrySaveAsync(conversation, first, 0, Ct));

        Assert.False(await store.TrySaveAsync(conversation, IntakeState.Empty with { Trade = "second" }, 0, Ct)); // already exists
        Assert.False(await store.TrySaveAsync(conversation, IntakeState.Empty with { Trade = "third" }, 7, Ct));  // wrong version

        Assert.Equal(("first", 1L), ((await store.GetAsync(conversation, Ct))!.State.Trade, (await store.GetAsync(conversation, Ct))!.Version));
    }

    [Fact]
    public async Task Sessions_are_per_tenant()
    {
        var conversation = NewConversation();
        await For("tenant-a-intake").Service.UpdateAsync(conversation, Engine("active_leak", A("leak_location", "ceiling")), Ct);

        Assert.Null(await For("tenant-b-intake").Store.GetAsync(conversation, Ct));
    }

    [Fact]
    public async Task Unknown_conversation_starts_empty() =>
        Assert.Same(IntakeState.Empty, await For("tenant-empty-intake").Service.GetAsync(NewConversation(), Ct));

    // --- retry limit ---

    [Fact]
    public async Task Update_gives_up_after_the_retry_limit_without_saving()
    {
        var store = new AlwaysConflictingStore();
        var service = new IntakeSessionService(store);

        await Assert.ThrowsAsync<IntakeSessionConflictException>(() =>
            service.UpdateAsync(NewConversation(), Engine("active_leak", A("leak_location", "ceiling")), Ct));

        Assert.Equal(IntakeSessionService.MaxRetries + 1, store.Attempts);
    }

    private sealed class AlwaysConflictingStore : IIntakeSessionStore
    {
        public int Attempts { get; private set; }

        public Task<StoredIntakeSession?> GetAsync(string conversationId, CancellationToken cancellationToken = default) =>
            Task.FromResult<StoredIntakeSession?>(new StoredIntakeSession(IntakeState.Empty, 1));

        public Task<bool> TrySaveAsync(string conversationId, IntakeState state, long expectedVersion, CancellationToken cancellationToken = default)
        {
            Attempts++;
            return Task.FromResult(false);
        }
    }
}
