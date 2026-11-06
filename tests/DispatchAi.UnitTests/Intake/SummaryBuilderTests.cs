using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>trade-intake spec: "Structured service summary separates reports from diagnosis".</summary>
public sealed class SummaryBuilderTests
{
    private static readonly string Workflows = Path.Combine(AppContext.BaseDirectory, "workflows");

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Workflows, "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Workflows, "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    private static TradeDefinition Plumbing => Registry.Value.GetLatest("plumbing")!;

    private static IntakeState Run(string category, params SubmittedAnswer[] answers) =>
        IntakeEngine.Apply(new IntakeOfferings([.. Registry.Value.Latest], [.. Registry.Value.Latest]), Rules.Value,
            IntakeState.Empty, new IntakeUpdate(null, answers, CategoryHint: category)).State;

    private static SubmittedAnswer A(string question, object value, bool uncertain = false) =>
        new(question, value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)value), uncertain);

    private static IntakeState CompletedLeak() => Run("active_leak",
        A("leak_location", "under_sink"), A("water_flowing_now", false), A("started_when", "Tuesday evening"));

    // --- spec: "Summary labels customer reports" ---

    [Fact]
    public void Technician_summary_begins_customer_reports_and_has_no_diagnosis_field()
    {
        var summary = SummaryBuilder.Build(CompletedLeak(), Plumbing);

        Assert.StartsWith("Customer reports", summary.TechnicianSummary);
        Assert.DoesNotContain(typeof(ServiceSummary).GetProperties(), p =>
            p.Name.Contains("diagnos", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("cause", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(ReportedAnswer).GetProperties(), p => p.Name.Contains("diagnos", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(ContentRules.FindDiagnosis(summary.TechnicianSummary));
    }

    [Fact]
    public void Completed_summary_has_trade_category_urgency_and_every_answer()
    {
        var summary = SummaryBuilder.Build(CompletedLeak(), Plumbing);

        Assert.Equal(("plumbing", "active_leak", "Active water leak", UrgencyLevel.Soon),
            (summary.Trade, summary.CategoryId, summary.CategoryLabel, summary.Urgency));
        Assert.Empty(summary.SafetyFlags);
        Assert.Equal(
            [("leak_location", "under sink", false), ("water_flowing_now", "no", false), ("started_when", "Tuesday evening", false)],
            summary.Answers.Select(a => (a.QuestionId, a.Value, a.Uncertain)));
        Assert.Equal(
            "Customer reports active water leak (plumbing); leak location: under sink; water flowing now: no; " +
            "started when: Tuesday evening. Urgency: soon.",
            summary.TechnicianSummary);
    }

    [Fact]
    public void Uncertain_answers_are_marked()
    {
        var state = Run("active_leak",
            A("leak_location", "ceiling", uncertain: true), A("water_flowing_now", false), new SubmittedAnswer("started_when", null, Uncertain: true));

        var summary = SummaryBuilder.Build(state, Plumbing);

        Assert.Equal((true, "ceiling"), (summary.Answers[0].Uncertain, summary.Answers[0].Value));
        Assert.Equal((true, (string?)null), (summary.Answers[2].Uncertain, summary.Answers[2].Value));
        Assert.Contains("leak location: ceiling (not sure)", summary.TechnicianSummary);
        Assert.Contains("Uncertain: leak location, started when.", summary.TechnicianSummary);
    }

    [Fact]
    public void Unanswered_optional_items_are_listed()
    {
        var summary = SummaryBuilder.Build(
            Run("water_heater", A("heater_fuel", "electric"), A("heater_symptom", "no_hot_water")), Plumbing);

        Assert.Equal(["heater_age"], summary.UnansweredOptional);
        Assert.Contains("Not answered: heater age.", summary.TechnicianSummary);
    }

    [Fact]
    public void Answers_follow_summary_field_order_and_include_tenant_questions()
    {
        var (effective, _) = EffectiveDefinitionBuilder.Build(Plumbing, new TenantTradeConfiguration("plumbing",
            ExtraBookingQuestions: [new ExtraBookingQuestion("extra_gate_code", "Is there a gate code?", AnswerType.Text, true)]));
        var state = IntakeEngine.Apply(new IntakeOfferings([effective!], [.. Registry.Value.Latest]), Rules.Value, IntakeState.Empty,
            new IntakeUpdate(null, [A("extra_gate_code", "4521"), A("started_when", "today"), A("leak_location", "toilet")], CategoryHint: "active_leak")).State;

        var summary = SummaryBuilder.Build(state, effective);

        Assert.Equal(["leak_location", "started_when", "extra_gate_code"], summary.Answers.Select(a => a.QuestionId));
        Assert.Contains("extra gate code: 4521", summary.TechnicianSummary);
    }

    [Fact]
    public void Escalated_call_is_flagged_and_says_so()
    {
        var state = Run("active_leak", A("leak_location", "ceiling"), A("water_flowing_now", true), A("near_electrical", true));

        var summary = SummaryBuilder.Build(state, Plumbing);

        Assert.Equal([SummaryBuilder.LifeSafetyFlag], summary.SafetyFlags);
        Assert.Equal("water_electrical_contact", summary.EscalatedRuleId);
        Assert.Equal(UrgencyLevel.Urgent, summary.Urgency);
        Assert.StartsWith("Customer reports", summary.TechnicianSummary);
        Assert.Contains("SAFETY ESCALATION: water electrical contact", summary.TechnicianSummary);
    }

    // Found by the task 10.1 script check: a call escalated before its problem was identified showed no urgency.
    [Fact]
    public void A_call_escalated_before_the_problem_was_identified_is_urgent()
    {
        var summary = SummaryBuilder.Build(IntakeState.Empty with { EscalatedRuleId = "electrical_arcing" }, definition: null);

        Assert.Equal(UrgencyLevel.Urgent, summary.Urgency);
        Assert.Equal([SummaryBuilder.LifeSafetyFlag], summary.SafetyFlags);
        Assert.Contains("escalated for safety (electrical arcing)", summary.TechnicianSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void Unidentified_problem_still_gets_a_customer_reports_summary()
    {
        var summary = SummaryBuilder.Build(IntakeState.Empty, definition: null);

        Assert.StartsWith("Customer reports", summary.TechnicianSummary);
        Assert.Null(summary.Urgency);
        Assert.Empty(summary.Answers);
    }

    [Fact]
    public void Escalation_before_identification_is_flagged()
    {
        var state = IntakeEngine.Apply(new IntakeOfferings([.. Registry.Value.Latest], [.. Registry.Value.Latest]), Rules.Value,
            IntakeState.Empty, new IntakeUpdate("I smell gas", [])).State;

        var summary = SummaryBuilder.Build(state, definition: null);

        Assert.Equal([SummaryBuilder.LifeSafetyFlag], summary.SafetyFlags);
        Assert.Contains("escalated for safety (gas odor)", summary.TechnicianSummary);
    }
}
