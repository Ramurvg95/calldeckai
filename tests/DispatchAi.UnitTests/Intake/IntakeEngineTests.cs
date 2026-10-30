using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>trade-intake spec: one question per turn, no repeats, contradictions and uncertainty.</summary>
public sealed class IntakeEngineTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    private static CategoryDefinition Category(string trade, string id) =>
        Registry.Value.GetLatest(trade)!.Categories.Single(c => c.Id == id);

    private static CategoryDefinition ActiveLeak => Category("plumbing", "active_leak");

    private static SubmittedAnswer A(string question, bool value, bool uncertain = false) => new(question, AnswerValue.Of(value), uncertain);

    private static SubmittedAnswer A(string question, string value, bool uncertain = false) => new(question, AnswerValue.Of(value), uncertain);

    private static (IntakeState State, IntakeResult Result) Run(CategoryDefinition category, IntakeState state, params SubmittedAnswer[] answers) =>
        IntakeEngine.Apply(category, state, new IntakeUpdate(null, answers));

    private static (IntakeState State, IntakeResult Result) Run(IntakeState state, params SubmittedAnswer[] answers) =>
        Run(ActiveLeak, state, answers);

    private static string AskedId(IntakeResult result) => Assert.IsType<AskResult>(result).Question.Id;

    // --- spec: "Single question returned" ---

    [Fact]
    public void Empty_active_leak_session_returns_exactly_one_question()
    {
        var (_, result) = Run(IntakeState.Empty);

        var ask = Assert.IsType<AskResult>(result);
        Assert.Equal("leak_location", ask.Question.Id);
        Assert.DoesNotContain(ask.Pending, q => q.Id == "leak_location");
    }

    [Fact]
    public void Pending_lists_the_other_applicable_questions_in_order()
    {
        var ask = Assert.IsType<AskResult>(Run(IntakeState.Empty).Result);

        // near_electrical only applies once water is known to be flowing.
        Assert.Equal(["water_flowing_now", "started_when"], ask.Pending.Select(q => q.Id));
    }

    [Fact]
    public void Pending_is_capped()
    {
        var ask = Assert.IsType<AskResult>(Run(Category("hvac", "unusual_noise_odor"), IntakeState.Empty).Result);

        Assert.True(ask.Pending.Count <= IntakeEngine.MaxPending);
    }

    // --- spec: "Volunteered answer skips the question" ---

    [Fact]
    public void Volunteered_answers_are_not_asked_again()
    {
        var (_, result) = Run(IntakeState.Empty, A("leak_location", "ceiling"), A("water_flowing_now", true));

        var ask = Assert.IsType<AskResult>(result);
        Assert.Equal("near_electrical", ask.Question.Id);
        Assert.DoesNotContain(ask.Pending.Select(q => q.Id), id => id is "leak_location" or "water_flowing_now");
    }

    [Fact]
    public void A_later_question_can_be_answered_before_it_is_asked()
    {
        var (state, result) = Run(IntakeState.Empty, A("started_when", "this morning"));

        Assert.Equal("leak_location", AskedId(result));
        (_, result) = Run(state, A("leak_location", "under_sink"), A("water_flowing_now", false));

        Assert.IsType<CompleteResult>(result);
    }

    // --- spec: "Contradiction triggers clarification" ---

    [Fact]
    public void Contradicting_answer_returns_clarification_naming_both_values_and_keeps_the_recorded_one()
    {
        var (state, _) = Run(IntakeState.Empty, A("water_flowing_now", false));

        var (newState, result) = Run(state, A("water_flowing_now", true));

        var clarify = Assert.IsType<ClarifyResult>(result);
        Assert.Equal("water_flowing_now", clarify.Question.Id);
        Assert.Equal(AnswerValue.Of(false), clarify.Recorded);
        Assert.Equal(AnswerValue.Of(true), clarify.Submitted);
        Assert.Equal(Answer.Certain(AnswerValue.Of(false)), newState.Answers["water_flowing_now"]);
    }

    [Fact]
    public void Answer_after_clarification_replaces_the_recorded_value()
    {
        var (state, _) = Run(IntakeState.Empty, A("leak_location", "ceiling"), A("water_flowing_now", false));
        (state, _) = Run(state, A("water_flowing_now", true));

        var (resolved, result) = Run(state, A("water_flowing_now", true));

        Assert.Equal(Answer.Certain(AnswerValue.Of(true)), resolved.Answers["water_flowing_now"]);
        Assert.Empty(resolved.PendingClarifications);
        Assert.Equal("near_electrical", AskedId(result));
    }

    [Fact]
    public void Caller_can_confirm_the_original_value_when_clarifying()
    {
        var (state, _) = Run(IntakeState.Empty, A("water_flowing_now", false));
        (state, _) = Run(state, A("water_flowing_now", true));

        var (resolved, _) = Run(state, A("water_flowing_now", false));

        Assert.Equal(Answer.Certain(AnswerValue.Of(false)), resolved.Answers["water_flowing_now"]);
    }

    [Fact]
    public void Other_answers_in_the_same_update_are_still_recorded()
    {
        var (state, _) = Run(IntakeState.Empty, A("water_flowing_now", false));

        var (newState, result) = Run(state, A("water_flowing_now", true), A("leak_location", "toilet"));

        Assert.IsType<ClarifyResult>(result);
        Assert.Equal(Answer.Certain(AnswerValue.Of("toilet")), newState.Answers["leak_location"]);
    }

    [Fact]
    public void First_conflict_in_definition_order_is_clarified()
    {
        var (state, _) = Run(IntakeState.Empty, A("leak_location", "ceiling"), A("water_flowing_now", false));

        var (_, result) = Run(state, A("water_flowing_now", true), A("leak_location", "toilet"));

        Assert.Equal("leak_location", Assert.IsType<ClarifyResult>(result).Question.Id);
    }

    [Fact]
    public void Repeating_the_same_answer_is_not_a_contradiction()
    {
        var (state, _) = Run(IntakeState.Empty, A("leak_location", "ceiling"));

        Assert.Equal("water_flowing_now", AskedId(Run(state, A("leak_location", "ceiling")).Result));
    }

    // --- spec: "Unsure answer accepted once" ---

    [Fact]
    public void Unsure_answer_is_recorded_as_uncertain_and_not_asked_again()
    {
        var (state, _) = Run(IntakeState.Empty, new SubmittedAnswer("started_when", null, Uncertain: true));

        Assert.True(state.Answers["started_when"].IsUncertain);
        Assert.Null(state.Answers["started_when"].Value);

        var (_, result) = Run(state, A("leak_location", "under_sink"), A("water_flowing_now", false));
        Assert.IsType<CompleteResult>(result);
    }

    [Fact]
    public void Uncertain_answer_satisfies_a_required_question()
    {
        var (_, result) = Run(IntakeState.Empty,
            A("leak_location", "ceiling"),
            A("water_flowing_now", false, uncertain: true),
            new SubmittedAnswer("started_when", null, Uncertain: true));

        Assert.IsType<CompleteResult>(result);
    }

    [Fact]
    public void Definite_answer_resolves_earlier_uncertainty_without_clarification()
    {
        var (state, _) = Run(IntakeState.Empty, A("water_flowing_now", false, uncertain: true));

        var (newState, result) = Run(state, A("water_flowing_now", true));

        Assert.IsType<AskResult>(result);
        Assert.Equal(Answer.Certain(AnswerValue.Of(true)), newState.Answers["water_flowing_now"]);
    }

    [Fact]
    public void Unsure_never_overrides_a_definite_answer()
    {
        var (state, _) = Run(IntakeState.Empty, A("water_flowing_now", true));

        var (newState, result) = Run(state, new SubmittedAnswer("water_flowing_now", null, Uncertain: true));

        Assert.IsType<AskResult>(result);
        Assert.Equal(Answer.Certain(AnswerValue.Of(true)), newState.Answers["water_flowing_now"]);
    }

    // --- invalid input ---

    [Theory]
    [InlineData("leak_location", "attic")]       // not an option
    [InlineData("water_flowing_now", "yes")]     // wrong type
    [InlineData("started_when", "   ")]          // empty text
    [InlineData("roof_pitch", "steep")]          // not a question here
    public void Invalid_answers_are_rejected_and_the_question_stays_unanswered(string question, string value)
    {
        var (state, result) = Run(IntakeState.Empty, A(question, value));

        Assert.Equal(question, Assert.Single(result.Rejected).QuestionId);
        Assert.False(state.Answers.ContainsKey(question));
    }

    [Fact]
    public void Text_answers_are_trimmed_and_length_capped()
    {
        var (state, _) = Run(IntakeState.Empty, A("started_when", "  yesterday  "));
        Assert.Equal(AnswerValue.Of("yesterday"), state.Answers["started_when"].Value);

        var (_, result) = Run(IntakeState.Empty, A("started_when", new string('x', IntakeEngine.MaxTextAnswerLength + 1)));
        Assert.Single(result.Rejected);
    }

    [Fact]
    public void Certain_answer_without_a_value_is_rejected() =>
        Assert.Single(Run(IntakeState.Empty, new SubmittedAnswer("leak_location", null)).Result.Rejected);

    // --- completion and purity ---

    [Fact]
    public void Trailing_optional_question_does_not_block_completion()
    {
        // water_heater ends with the optional heater_age.
        var (_, result) = Run(Category("plumbing", "water_heater"), IntakeState.Empty,
            A("heater_fuel", "electric"), A("heater_symptom", "no_hot_water"));

        Assert.IsType<CompleteResult>(result);
    }

    [Fact]
    public void Optional_question_before_a_required_one_is_asked()
    {
        // not_cooling: equipment_running, vent_air_temp, outdoor_unit_running, ice_on_unit (optional), started_when.
        var (_, result) = Run(Category("hvac", "not_cooling"), IntakeState.Empty,
            A("equipment_running", true), A("vent_air_temp", "warm"), A("outdoor_unit_running", "yes"));

        Assert.Equal("ice_on_unit", AskedId(result));
    }

    [Fact]
    public void Apply_does_not_change_the_input_state()
    {
        var (state, _) = Run(IntakeState.Empty, A("leak_location", "ceiling"));

        Run(state, A("water_flowing_now", true));

        Assert.Single(state.Answers);
        Assert.Empty(IntakeState.Empty.Answers);
    }
}
