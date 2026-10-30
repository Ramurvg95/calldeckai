using DispatchAi.Application.Intake;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.IntegrationTests.Contracts;

/// <summary>What every <see cref="IIntakeSessionStore"/> must do, whatever the database (design D7, "exit path").</summary>
public abstract class IntakeSessionStoreContract
{
    protected abstract IIntakeSessionStore CreateStore(string tenantId);

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewTenant() => $"t-{Guid.NewGuid():N}";

    private static string NewConversation() => $"conv-{Guid.NewGuid():N}";

    private static IntakeState FullState() => new(
        new Dictionary<string, Answer>
        {
            ["leak_location"] = Answer.Certain(AnswerValue.Of("ceiling")),
            ["water_flowing_now"] = Answer.Certain(AnswerValue.Of(true)),
            ["near_electrical"] = Answer.Uncertain(AnswerValue.Of(false)),
            ["started_when"] = Answer.Uncertain(),
        },
        new HashSet<string> { "water_flowing_now" },
        Trade: "plumbing",
        DefinitionVersion: 1,
        CategoryId: "active_leak",
        EscalatedRuleId: "water_electrical_contact");

    [Fact]
    public async Task Unknown_session_is_null() =>
        Assert.Null(await CreateStore(NewTenant()).GetAsync(NewConversation(), Ct));

    [Fact]
    public async Task First_save_creates_version_1_and_round_trips_the_whole_state()
    {
        var store = CreateStore(NewTenant());
        var conversation = NewConversation();
        var state = FullState();

        Assert.True(await store.TrySaveAsync(conversation, state, expectedVersion: 0, Ct));

        var stored = await store.GetAsync(conversation, Ct);
        Assert.Equal(1, stored!.Version);
        Assert.Equal(state.Answers.OrderBy(a => a.Key), stored.State.Answers.OrderBy(a => a.Key));
        Assert.Equal(state.PendingClarifications, stored.State.PendingClarifications);
        Assert.Equal(
            (state.Trade, state.DefinitionVersion, state.CategoryId, state.EscalatedRuleId),
            (stored.State.Trade, stored.State.DefinitionVersion, stored.State.CategoryId, stored.State.EscalatedRuleId));
    }

    [Fact]
    public async Task Save_with_the_current_version_succeeds_and_increments_it()
    {
        var store = CreateStore(NewTenant());
        var conversation = NewConversation();
        await store.TrySaveAsync(conversation, IntakeState.Empty, 0, Ct);

        Assert.True(await store.TrySaveAsync(conversation, FullState(), expectedVersion: 1, Ct));

        var stored = await store.GetAsync(conversation, Ct);
        Assert.Equal((2L, "active_leak"), (stored!.Version, stored.State.CategoryId));
    }

    [Theory]
    [InlineData(0)] // creating a session that already exists
    [InlineData(5)] // a version that was never read
    public async Task Save_with_a_stale_version_fails_and_changes_nothing(long staleVersion)
    {
        var store = CreateStore(NewTenant());
        var conversation = NewConversation();
        await store.TrySaveAsync(conversation, IntakeState.Empty with { Trade = "original" }, 0, Ct);

        Assert.False(await store.TrySaveAsync(conversation, FullState(), staleVersion, Ct));

        var stored = await store.GetAsync(conversation, Ct);
        Assert.Equal((1L, "original"), (stored!.Version, stored.State.Trade));
    }

    [Fact]
    public async Task Save_to_a_missing_session_with_a_version_fails() =>
        Assert.False(await CreateStore(NewTenant()).TrySaveAsync(NewConversation(), FullState(), expectedVersion: 1, Ct));

    [Fact]
    public async Task Concurrent_saves_against_the_same_version_have_exactly_one_winner()
    {
        var store = CreateStore(NewTenant());
        var conversation = NewConversation();
        await store.TrySaveAsync(conversation, IntakeState.Empty, 0, Ct);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            Task.Run(() => store.TrySaveAsync(conversation, IntakeState.Empty with { Trade = $"writer-{i}" }, 1, Ct), Ct)));

        Assert.Single(results, saved => saved);
        Assert.Equal(2, (await store.GetAsync(conversation, Ct))!.Version);
    }

    [Fact]
    public async Task Sessions_are_per_tenant()
    {
        var conversation = NewConversation();
        await CreateStore(NewTenant()).TrySaveAsync(conversation, FullState(), 0, Ct);

        var other = CreateStore(NewTenant());
        Assert.Null(await other.GetAsync(conversation, Ct));
        Assert.True(await other.TrySaveAsync(conversation, IntakeState.Empty, 0, Ct)); // its own, independent session
    }
}
