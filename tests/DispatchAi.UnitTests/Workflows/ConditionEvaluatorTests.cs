using DispatchAi.Domain.Workflows;

namespace DispatchAi.UnitTests.Workflows;

public sealed class ConditionEvaluatorTests
{
    private static readonly Dictionary<string, Answer> NoAnswers = [];

    private static readonly Dictionary<string, Answer> LeakAnswers = new()
    {
        ["leak_location"] = Answer.Certain(AnswerValue.Of("ceiling")),
        ["water_flowing_now"] = Answer.Certain(AnswerValue.Of(true)),
        ["started_when"] = Answer.Uncertain(),
        ["gas_odor"] = Answer.Uncertain(AnswerValue.Of(false)),
    };

    private static bool Eval(Condition condition, IReadOnlyDictionary<string, Answer> answers) =>
        ConditionEvaluator.Evaluate(condition, answers);

    // --- eq ---

    [Fact]
    public void Eq_matches_equal_boolean() =>
        Assert.True(Eval(new EqCondition("water_flowing_now", AnswerValue.Of(true)), LeakAnswers));

    [Fact]
    public void Eq_rejects_different_boolean() =>
        Assert.False(Eval(new EqCondition("water_flowing_now", AnswerValue.Of(false)), LeakAnswers));

    [Fact]
    public void Eq_matches_equal_choice() =>
        Assert.True(Eval(new EqCondition("leak_location", AnswerValue.Of("ceiling")), LeakAnswers));

    [Fact]
    public void Eq_choice_comparison_is_ordinal() =>
        Assert.False(Eval(new EqCondition("leak_location", AnswerValue.Of("Ceiling")), LeakAnswers));

    [Fact]
    public void Eq_does_not_match_across_types() =>
        Assert.False(Eval(new EqCondition("water_flowing_now", AnswerValue.Of("true")), LeakAnswers));

    [Fact]
    public void Eq_is_false_when_unanswered() =>
        Assert.False(Eval(new EqCondition("water_flowing_now", AnswerValue.Of(true)), NoAnswers));

    [Fact]
    public void Eq_is_false_for_uncertain_answer_without_value() =>
        Assert.False(Eval(new EqCondition("started_when", AnswerValue.Of("today")), LeakAnswers));

    [Fact]
    public void Eq_matches_best_guess_of_uncertain_answer() =>
        Assert.True(Eval(new EqCondition("gas_odor", AnswerValue.Of(false)), LeakAnswers));

    // --- in ---

    [Fact]
    public void In_matches_when_value_is_listed() =>
        Assert.True(Eval(
            new InCondition("leak_location", [AnswerValue.Of("under_sink"), AnswerValue.Of("ceiling")]),
            LeakAnswers));

    [Fact]
    public void In_rejects_when_value_is_not_listed() =>
        Assert.False(Eval(
            new InCondition("leak_location", [AnswerValue.Of("under_sink"), AnswerValue.Of("toilet")]),
            LeakAnswers));

    [Fact]
    public void In_is_false_when_unanswered() =>
        Assert.False(Eval(new InCondition("leak_location", [AnswerValue.Of("ceiling")]), NoAnswers));

    [Fact]
    public void In_with_empty_list_is_false() =>
        Assert.False(Eval(new InCondition("leak_location", []), LeakAnswers));

    // --- answered ---

    [Fact]
    public void Answered_is_true_for_certain_answer() =>
        Assert.True(Eval(new AnsweredCondition("leak_location"), LeakAnswers));

    [Fact]
    public void Answered_is_true_for_uncertain_answer() =>
        Assert.True(Eval(new AnsweredCondition("started_when"), LeakAnswers));

    [Fact]
    public void Answered_is_false_when_unanswered() =>
        Assert.False(Eval(new AnsweredCondition("near_electrical"), LeakAnswers));

    // --- uncertain ---

    [Fact]
    public void Uncertain_is_true_for_uncertain_answer_without_value() =>
        Assert.True(Eval(new UncertainCondition("started_when"), LeakAnswers));

    [Fact]
    public void Uncertain_is_true_for_uncertain_answer_with_best_guess() =>
        Assert.True(Eval(new UncertainCondition("gas_odor"), LeakAnswers));

    [Fact]
    public void Uncertain_is_false_for_certain_answer() =>
        Assert.False(Eval(new UncertainCondition("leak_location"), LeakAnswers));

    [Fact]
    public void Uncertain_is_false_when_unanswered() =>
        Assert.False(Eval(new UncertainCondition("near_electrical"), LeakAnswers));

    // --- all / any / not ---

    private static readonly Condition True = new AnsweredCondition("leak_location");
    private static readonly Condition False = new AnsweredCondition("near_electrical");

    [Theory]
    [InlineData(new[] { true, true }, true)]
    [InlineData(new[] { true, false }, false)]
    [InlineData(new[] { false, false }, false)]
    [InlineData(new bool[0], true)]
    public void All_requires_every_child(bool[] children, bool expected) =>
        Assert.Equal(expected, Eval(new AllCondition([.. children.Select(Leaf)]), LeakAnswers));

    [Theory]
    [InlineData(new[] { true, true }, true)]
    [InlineData(new[] { true, false }, true)]
    [InlineData(new[] { false, false }, false)]
    [InlineData(new bool[0], false)]
    public void Any_requires_one_child(bool[] children, bool expected) =>
        Assert.Equal(expected, Eval(new AnyCondition([.. children.Select(Leaf)]), LeakAnswers));

    [Fact]
    public void Not_negates_true() => Assert.False(Eval(new NotCondition(True), LeakAnswers));

    [Fact]
    public void Not_negates_false() => Assert.True(Eval(new NotCondition(False), LeakAnswers));

    [Fact]
    public void Not_eq_is_true_when_unanswered() =>
        Assert.True(Eval(new NotCondition(new EqCondition("near_electrical", AnswerValue.Of(true))), LeakAnswers));

    private static Condition Leaf(bool value) => value ? True : False;

    // --- nesting ---

    // The D16 gas rule shape: gas_odor = yes, or unsure.
    private static readonly Condition GasOdorYesOrUnsure = new AnyCondition(
    [
        new EqCondition("gas_odor", AnswerValue.Of(true)),
        new UncertainCondition("gas_odor"),
    ]);

    [Fact]
    public void Nested_any_matches_uncertain_branch() =>
        Assert.True(Eval(GasOdorYesOrUnsure, LeakAnswers));

    [Fact]
    public void Nested_any_rejects_certain_no()
    {
        var answers = new Dictionary<string, Answer> { ["gas_odor"] = Answer.Certain(AnswerValue.Of(false)) };

        Assert.False(Eval(GasOdorYesOrUnsure, answers));
    }

    [Fact]
    public void Deeply_nested_condition_combines_all_operators()
    {
        // all( flowing, any( location in [ceiling, wall_or_floor], uncertain(started_when) ), not( answered(near_electrical) ) )
        var condition = new AllCondition(
        [
            new EqCondition("water_flowing_now", AnswerValue.Of(true)),
            new AnyCondition(
            [
                new InCondition("leak_location", [AnswerValue.Of("ceiling"), AnswerValue.Of("wall_or_floor")]),
                new UncertainCondition("started_when"),
            ]),
            new NotCondition(new AnsweredCondition("near_electrical")),
        ]);

        Assert.True(Eval(condition, LeakAnswers));

        var withNearElectrical = new Dictionary<string, Answer>(LeakAnswers)
        {
            ["near_electrical"] = Answer.Certain(AnswerValue.Of(false)),
        };
        Assert.False(Eval(condition, withNearElectrical));
    }

    [Fact]
    public void Double_negation_restores_value() =>
        Assert.True(Eval(new NotCondition(new NotCondition(True)), LeakAnswers));

    // --- spec example (trade-intake: plumbing follow-ups depend on leak details) ---

    private static readonly QuestionDefinition NearElectrical = new(
        "near_electrical",
        "Is the water near any outlets, appliances, or the electrical panel?",
        AnswerType.Boolean,
        Options: [],
        Required: true,
        SafetyRelevant: true,
        When: new AllCondition([new EqCondition("water_flowing_now", AnswerValue.Of(true))]));

    [Fact]
    public void Near_electrical_applies_when_water_is_flowing()
    {
        var answers = new Dictionary<string, Answer>
        {
            ["leak_location"] = Answer.Certain(AnswerValue.Of("ceiling")),
            ["water_flowing_now"] = Answer.Certain(AnswerValue.Of(true)),
        };

        Assert.True(Eval(NearElectrical.When!, answers));
    }

    [Fact]
    public void Near_electrical_does_not_apply_for_slow_drip()
    {
        var answers = new Dictionary<string, Answer>
        {
            ["leak_location"] = Answer.Certain(AnswerValue.Of("under_sink")),
            ["water_flowing_now"] = Answer.Certain(AnswerValue.Of(false)),
        };

        Assert.False(Eval(NearElectrical.When!, answers));
    }
}
