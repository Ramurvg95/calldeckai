using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>Call-flow-fixes task 2.2: choice answers named in the caller's own sentence (design F4), on the real definitions.</summary>
public sealed class StatedAnswersTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    private static CategoryDefinition Category(string trade, string id) => Registry.Value.GetLatest(trade)!.Categories.Single(c => c.Id == id);

    private static IReadOnlyList<SubmittedAnswer> Infer(string statement, CategoryDefinition? category = null, IReadOnlyList<SubmittedAnswer>? submitted = null, Dictionary<string, Answer>? answers = null) =>
        StatedAnswers.Infer(category ?? Category("plumbing", "active_leak"), answers ?? [], new IntakeUpdate(statement, submitted ?? []));

    private static string? Location(string statement) =>
        Infer(statement).SingleOrDefault(a => a.QuestionId == "leak_location") is { Value: TextValue value } ? value.Value : null;

    [Theory]
    [InlineData("Hi, I have a leak in my kitchen ceiling.", "ceiling")] // run 2, call 1 again: asked anyway
    [InlineData("There's water dripping from the ceilings", "ceiling")] // plural
    [InlineData("it's leaking under the sink", "under_sink")] // small words between
    [InlineData("water all over the floor", "wall_or_floor")] // either part of "a or b"
    [InlineData("my water heater is leaking", "water_heater")]
    public void An_option_named_in_the_sentence_is_inferred(string statement, string option) => Assert.Equal(option, Location(statement));

    [Theory]
    [InlineData("the toilet is leaking onto the floor")] // two options named
    [InlineData("there is water near the heater")] // words far apart
    [InlineData("I have a leak")] // none named
    [InlineData("it's leaking somewhere other than the kitchen")] // "other" is never inferred
    [InlineData("the sink under the window")] // the words of under_sink in the wrong order
    [InlineData("it's not the ceiling, it's somewhere else")] // denied
    public void Nothing_is_inferred_without_exactly_one_named_option(string statement) => Assert.Null(Location(statement));

    [Fact]
    public void An_answer_submitted_in_the_same_turn_wins() =>
        Assert.Empty(Infer("leak in my ceiling", submitted: [new SubmittedAnswer("leak_location", AnswerValue.Of("toilet"))]));

    [Fact]
    public void An_answered_question_is_not_inferred_again() =>
        Assert.Empty(Infer("now it's the ceiling", answers: new() { ["leak_location"] = Answer.Certain(AnswerValue.Of("toilet")) }));

    [Fact]
    public void Only_choice_questions_are_inferred() =>
        Assert.All(Infer("it's flowing from the ceiling, started an hour ago"), a => Assert.Equal("leak_location", a.QuestionId));

    [Fact]
    public void The_engine_records_the_stated_answer_and_asks_the_next_question()
    {
        var category = Category("plumbing", "active_leak");

        var (state, result) = IntakeEngine.Apply(category, IntakeState.Empty with { CategoryId = category.Id }, new IntakeUpdate("Hi, I have a leak in my kitchen ceiling.", []));

        Assert.Equal("ceiling", ((TextValue)state.Answers["leak_location"].Value!).Value);
        Assert.Equal("water_flowing_now", Assert.IsType<AskResult>(result).Question.Id);
    }

    [Fact]
    public void An_inferred_answer_goes_through_the_safety_screen()
    {
        var rules = DispatchAi.Infrastructure.Safety.SafetyRulesLoader.Load(
            Path.Combine(AppContext.BaseDirectory, "workflows", "safety-rules.v1.json"), DispatchAi.Infrastructure.Safety.SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false);
        var hvac = Registry.Value.GetLatest("hvac")!;
        var started = IntakeState.Empty with { Trade = "hvac", DefinitionVersion = hvac.Version, CategoryId = "unusual_noise_odor" };
        var offerings = new IntakeOfferings([hvac], [.. Registry.Value.Latest]);
        const string statement = "there's a rotten-egg odor coming from the furnace";

        var withoutInference = DispatchAi.Domain.Safety.SafetyScreen.Screen(rules, statement, new Dictionary<string, Answer>());
        var (state, result) = IntakeEngine.Apply(offerings, rules, started, new IntakeUpdate(statement, []));

        Assert.Null(withoutInference); // the phrase alone does not match the hyphenated words
        Assert.Equal("rotten_egg", ((TextValue)state.Answers["odor_type"].Value!).Value);
        Assert.Equal("gas_odor", Assert.IsType<SafetyEscalationResult>(result).RuleId);
    }

    [Fact]
    public void A_denied_option_is_not_inferred()
    {
        var category = Category("hvac", "unusual_noise_odor");

        Assert.DoesNotContain(Infer("there's no noise, just a bad smell", category), a => a.QuestionId == "noise_or_odor");
        Assert.Contains(Infer("there's a loud noise when it starts", category), a => a.QuestionId == "noise_or_odor" && ((TextValue)a.Value!).Value == "noise");
    }
}
