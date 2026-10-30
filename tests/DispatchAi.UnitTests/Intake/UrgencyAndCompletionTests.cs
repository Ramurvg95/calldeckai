using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>trade-intake spec: urgency is classified by definition rules; completion determines the next action.</summary>
public sealed class UrgencyAndCompletionTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    private static CategoryDefinition Category(string trade, string id) =>
        Registry.Value.GetLatest(trade)!.Categories.Single(c => c.Id == id);

    private static Dictionary<string, Answer> Answers(params (string Question, object Value)[] answers) =>
        answers.ToDictionary(a => a.Question, a => Answer.Certain(a.Value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)a.Value)));

    private static UrgencyLevel Urgency(string trade, string category, params (string, object)[] answers) =>
        UrgencyClassifier.Classify(Category(trade, category), Answers(answers));

    // --- spec scenarios ---

    [Fact]
    public void Active_leak_with_water_flowing_is_urgent() =>
        Assert.Equal(UrgencyLevel.Urgent, Urgency("plumbing", "active_leak", ("water_flowing_now", true)));

    [Fact]
    public void Dripping_faucet_is_routine() =>
        Assert.Equal(UrgencyLevel.Routine, Urgency("plumbing", "fixture", ("symptom", "dripping_faucet")));

    // --- rule order and defaults ---

    [Fact]
    public void Active_leak_without_flow_falls_back_to_the_default() =>
        Assert.Equal(UrgencyLevel.Soon, Urgency("plumbing", "active_leak", ("water_flowing_now", false)));

    [Theory]
    [InlineData(true, true, UrgencyLevel.Urgent)]   // first rule: backing up AND other drains affected
    [InlineData(true, false, UrgencyLevel.Soon)]    // second rule: backing up only
    [InlineData(false, true, UrgencyLevel.Routine)] // no rule matches: default
    public void First_matching_rule_wins(bool backingUp, bool multiple, UrgencyLevel expected) =>
        Assert.Equal(expected, Urgency("plumbing", "clogged_drain",
            ("water_backing_up", backingUp), ("multiple_fixtures_affected", multiple)));

    [Fact]
    public void Rules_are_evaluated_in_order_even_when_a_later_rule_also_matches()
    {
        var category = new CategoryDefinition("c", "C", ["c"], [new QuestionDefinition("q", "Q?", AnswerType.Boolean, [], true)],
            [
                new UrgencyRule(new EqCondition("q", AnswerValue.Of(true)), UrgencyLevel.Routine),
                new UrgencyRule(new EqCondition("q", AnswerValue.Of(true)), UrgencyLevel.Urgent),
            ],
            UrgencyLevel.Soon, BookingPolicy.OfferBooking, [], []);

        Assert.Equal(UrgencyLevel.Routine, UrgencyClassifier.Classify(category, Answers(("q", true))));
    }

    [Fact]
    public void Category_with_only_a_default_uses_it() =>
        Assert.Equal(UrgencyLevel.Urgent, Urgency("electrical", "sparks_burning_smell"));

    [Fact]
    public void Uncertain_best_guess_is_used_for_urgency()
    {
        var answers = new Dictionary<string, Answer> { ["water_flowing_now"] = Answer.Uncertain(AnswerValue.Of(true)) };

        Assert.Equal(UrgencyLevel.Urgent, UrgencyClassifier.Classify(Category("plumbing", "active_leak"), answers));
    }

    [Fact]
    public void Unsure_without_a_guess_does_not_match_a_value_rule()
    {
        var answers = new Dictionary<string, Answer> { ["water_flowing_now"] = Answer.Uncertain() };

        Assert.Equal(UrgencyLevel.Soon, UrgencyClassifier.Classify(Category("plumbing", "active_leak"), answers));
    }

    // --- completion through the engine ---

    private static IntakeResult Complete(CategoryDefinition category, params SubmittedAnswer[] answers) =>
        IntakeEngine.Apply(category, IntakeState.Empty, new IntakeUpdate(null, answers)).Result;

    private static SubmittedAnswer A(string question, object value) =>
        new(question, value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)value));

    [Fact]
    public void Completed_intake_returns_one_next_action_and_the_urgency()
    {
        var result = Complete(Category("plumbing", "active_leak"),
            A("leak_location", "ceiling"), A("water_flowing_now", true), A("near_electrical", false), A("started_when", "an hour ago"));

        var complete = Assert.IsType<CompleteResult>(result);
        Assert.Equal((BookingPolicy.OfferBooking, UrgencyLevel.Urgent), (complete.Next, complete.Urgency));
    }

    [Fact]
    public void Lead_only_category_completes_with_capture_lead()
    {
        // Spec "Lead-only category": a tenant has set HVAC unusual_noise_odor to lead only.
        var (effective, errors) = EffectiveDefinitionBuilder.Build(Registry.Value.GetLatest("hvac")!,
            new TenantTradeConfiguration("hvac", BookingPolicyOverrides: new Dictionary<string, BookingPolicy>
            {
                ["unusual_noise_odor"] = BookingPolicy.CaptureLead,
            }));
        Assert.Empty(errors);
        var category = effective!.Categories.Single(c => c.Id == "unusual_noise_odor");

        var result = Complete(category,
            A("mode", "cooling"), A("noise_or_odor", "noise"), A("equipment_running", true),
            A("noise_type", "rattling"), A("started_when", "today"));

        Assert.Equal(BookingPolicy.CaptureLead, Assert.IsType<CompleteResult>(result).Next);
    }

    [Fact]
    public void Handoff_override_completes_with_handoff()
    {
        var (effective, _) = EffectiveDefinitionBuilder.Build(Registry.Value.GetLatest("plumbing")!,
            new TenantTradeConfiguration("plumbing", BookingPolicyOverrides: new Dictionary<string, BookingPolicy>
            {
                ["sewer"] = BookingPolicy.Handoff,
            }));

        var result = Complete(effective!.Categories.Single(c => c.Id == "sewer"),
            A("sewage_backup", false), A("sewage_smell", true), A("started_when", "this week"));

        var complete = Assert.IsType<CompleteResult>(result);
        Assert.Equal((BookingPolicy.Handoff, UrgencyLevel.Soon), (complete.Next, complete.Urgency));
    }

    [Fact]
    public void Platform_policy_is_used_without_an_override() =>
        Assert.Equal(BookingPolicy.OfferBooking, Assert.IsType<CompleteResult>(Complete(Category("hvac", "unusual_noise_odor"),
            A("mode", "cooling"), A("noise_or_odor", "noise"), A("equipment_running", true),
            A("noise_type", "rattling"), A("started_when", "today"))).Next);

    [Fact]
    public void Urgency_from_tool_arguments_cannot_exist() =>
        // Urgency is not part of the update at all: the only way to influence it is through recorded answers.
        Assert.DoesNotContain(typeof(IntakeUpdate).GetProperties(), p => p.Name.Contains("Urgency", StringComparison.OrdinalIgnoreCase));
}
