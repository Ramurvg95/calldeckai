using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>trade-intake spec: category selection is limited to the tenant's enabled offerings.</summary>
public sealed class CategoryClassificationTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    // Classification is tested on its own here; safety screening has its own tests.
    private static readonly DispatchAi.Domain.Safety.SafetyRuleSet NoRules = new(1, [], new Dictionary<string, string>());

    private static IntakeOfferings Offering(params string[] trades) => Offering(trades, []);

    private static IntakeOfferings Offering(string[] trades, TenantTradeConfiguration[] configurations)
    {
        var offered = trades.Select(t =>
        {
            var (definition, errors) = EffectiveDefinitionBuilder.Build(
                Registry.Value.GetLatest(t)!, configurations.FirstOrDefault(c => c.Trade == t));
            Assert.Empty(errors);
            return definition!;
        }).ToList();

        return new IntakeOfferings(offered, [.. Registry.Value.Latest]);
    }

    private static (IntakeState State, IntakeResult Result) Say(
        IntakeOfferings offerings, string? statement, string? tradeHint = null, string? categoryHint = null, params SubmittedAnswer[] answers) =>
        IntakeEngine.Apply(offerings, NoRules, IntakeState.Empty, new IntakeUpdate(statement, answers, tradeHint, categoryHint));

    // --- spec: "Electrical request to a plumbing-only business" ---

    [Fact]
    public void Electrical_flicker_at_a_plumbing_only_business_is_not_offered_and_asks_nothing()
    {
        var (state, result) = Say(Offering("plumbing"), "My lights keep flickering in the kitchen");

        var notOffered = Assert.IsType<NotOfferedResult>(result);
        Assert.Equal(("electrical", "flickering_lights"), (notOffered.Trade, notOffered.CategoryId));
        Assert.Null(state.CategoryId);
        Assert.Null(state.Trade);
    }

    [Fact]
    public void Category_hint_for_an_unoffered_category_is_not_offered() =>
        Assert.IsType<NotOfferedResult>(Say(Offering("plumbing"), "help", categoryHint: "flickering_lights").Result);

    // --- spec: "Multi-trade business asks which trade" ---

    [Fact]
    public void Multi_trade_business_with_no_trade_identified_asks_to_describe_the_problem()
    {
        var (state, result) = Say(Offering("plumbing", "hvac"), statement: null);

        var identify = Assert.IsType<IdentifyProblemResult>(result);
        Assert.Equal(IntakeEngine.DescribeProblemQuestion, identify.QuestionText);
        Assert.Null(state.CategoryId);
    }

    [Fact]
    public void Statement_with_no_recognisable_problem_asks_to_describe_it() =>
        Assert.IsType<IdentifyProblemResult>(Say(Offering("plumbing", "hvac"), "Hi, I need someone to come out").Result);

    // --- spec: "Plumbing call uses plumbing categories only" ---

    [Fact]
    public void Plumbing_only_business_classifies_a_leak_into_plumbing()
    {
        var (state, result) = Say(Offering("plumbing"), "There's water leaking through my ceiling");

        Assert.Equal(("plumbing", 1, "active_leak"), (state.Trade, state.DefinitionVersion, state.CategoryId));
        Assert.Equal("leak_location", Assert.IsType<AskResult>(result).Question.Id);
    }

    [Fact]
    public void Plumbing_only_business_does_not_take_an_hvac_problem() =>
        Assert.Equal("hvac", Assert.IsType<NotOfferedResult>(Say(Offering("plumbing"), "My AC is not cooling at all").Result).Trade);

    [Fact]
    public void Category_disabled_by_the_tenant_is_not_offered()
    {
        var offering = Offering(["plumbing"], [new TenantTradeConfiguration("plumbing", EnabledCategories: ["active_leak"])]);

        var notOffered = Assert.IsType<NotOfferedResult>(Say(offering, "There's a sewer smell in the basement").Result);

        Assert.Equal("sewer", notOffered.CategoryId);
    }

    // --- scoring ---

    [Fact]
    public void Specific_phrase_outweighs_a_generic_word() =>
        // "leaking" suggests active_leak; "water heater" is a two-word, more specific match.
        Assert.Equal("water_heater", Say(Offering("plumbing"), "My water heater is leaking").State.CategoryId);

    [Fact]
    public void Matching_is_case_insensitive_on_whole_words()
    {
        Assert.Equal("flickering_lights", Say(Offering("electrical"), "FLICKERING lights").State.CategoryId);
        Assert.Null(Say(Offering("plumbing"), "the leakage report").State.CategoryId); // "leak" is not a whole word here
    }

    [Fact]
    public void Ambiguous_statement_is_not_guessed() =>
        // "leak" (active_leak) and "sink" (fixture) both score 1.
        Assert.IsType<IdentifyProblemResult>(Say(Offering("plumbing"), "There's a leak under my sink").Result);

    [Fact]
    public void Equally_good_matches_ask_with_the_offered_candidates()
    {
        // "drain" (clogged_drain) and "toilet" (fixture) both score 1.
        var identify = Assert.IsType<IdentifyProblemResult>(Say(Offering("plumbing"), "the toilet drain").Result);

        Assert.Equal(["clogged_drain", "fixture"], identify.Candidates.Select(c => c.CategoryId).Order());
    }

    [Fact]
    public void Tie_between_categories_the_tenant_does_not_offer_is_not_offered() =>
        // "breaker" (breaker_tripping) and "outlet" (dead_outlets) tie; neither is plumbing.
        Assert.Equal("electrical", Assert.IsType<NotOfferedResult>(Say(Offering("plumbing"), "breaker and outlet").Result).Trade);

    // --- untrusted hints ---

    [Fact]
    public void Valid_category_hint_selects_the_category() =>
        Assert.Equal("sewer", Say(Offering("plumbing"), "it's bad", categoryHint: "sewer").State.CategoryId);

    [Fact]
    public void Unknown_category_hint_is_ignored_and_the_statement_decides() =>
        Assert.Equal("active_leak", Say(Offering("plumbing"), "water leaking everywhere", categoryHint: "roof_repair").State.CategoryId);

    [Fact]
    public void Trade_hint_narrows_the_search()
    {
        // "no power to furnace" is HVAC; with an electrical hint, only electrical categories are considered.
        Assert.Equal("hvac", Say(Offering("hvac", "electrical"), "no power to furnace").State.Trade);
        Assert.Equal("electrical", Say(Offering("hvac", "electrical"), "no power", tradeHint: "electrical").State.Trade);
    }

    [Fact]
    public void Unknown_trade_hint_is_ignored() =>
        Assert.Equal("plumbing", Say(Offering("plumbing"), "a clogged drain", tradeHint: "roofing").State.Trade);

    // --- answers around classification ---

    [Fact]
    public void Answers_volunteered_with_the_first_statement_are_applied_to_the_identified_category()
    {
        var (state, result) = Say(Offering("plumbing"), "Water is leaking from the ceiling and it's pouring",
            answers: [new SubmittedAnswer("leak_location", AnswerValue.Of("ceiling")), new SubmittedAnswer("water_flowing_now", AnswerValue.Of(true))]);

        Assert.Equal(2, state.Answers.Count);
        Assert.Equal("near_electrical", Assert.IsType<AskResult>(result).Question.Id);
    }

    [Fact]
    public void Answers_before_identification_are_rejected_with_a_reason()
    {
        var (state, result) = Say(Offering("plumbing", "hvac"), "hello", answers: [new SubmittedAnswer("leak_location", AnswerValue.Of("ceiling"))]);

        Assert.Contains("not identified yet", Assert.Single(result.Rejected).Reason);
        Assert.Empty(state.Answers);
    }

    [Fact]
    public void Classified_session_keeps_its_category_on_later_turns()
    {
        var offering = Offering("plumbing", "electrical");
        var (state, _) = Say(offering, "There's water leaking through my ceiling");

        // A later statement mentioning another trade does not re-classify the session.
        var (next, result) = IntakeEngine.Apply(offering, NoRules, state, new IntakeUpdate("the breaker is fine", []));

        Assert.Equal("active_leak", next.CategoryId);
        Assert.Equal("leak_location", Assert.IsType<AskResult>(result).Question.Id);
    }

    [Fact]
    public void Tenant_extra_questions_come_with_the_classified_category()
    {
        var offering = Offering(["plumbing"], [new TenantTradeConfiguration("plumbing",
            ExtraBookingQuestions: [new ExtraBookingQuestion("extra_gate_code", "Is there a gate code?", AnswerType.Text, true)])]);

        var (state, _) = Say(offering, "My toilet keeps running",
            answers:
            [
                new SubmittedAnswer("fixture_type", AnswerValue.Of("toilet")),
                new SubmittedAnswer("symptom", AnswerValue.Of("running_toilet")),
                new SubmittedAnswer("started_when", AnswerValue.Of("last week")),
            ]);
        var (_, result) = IntakeEngine.Apply(offering, NoRules, state, new IntakeUpdate(null, []));

        Assert.Equal("extra_gate_code", Assert.IsType<AskResult>(result).Question.Id);
    }

    [Fact]
    public void Session_continued_with_a_different_definition_version_fails_loudly()
    {
        var (state, _) = Say(Offering("plumbing"), "There's water leaking through my ceiling");
        Assert.NotNull(state.CategoryId);

        Assert.Throws<InvalidOperationException>(() =>
            IntakeEngine.Apply(Offering("plumbing"), NoRules, state with { DefinitionVersion = 2 }, new IntakeUpdate(null, [])));
    }
}
