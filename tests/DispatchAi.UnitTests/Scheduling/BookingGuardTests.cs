using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Profiles;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Scheduling;

/// <summary>scheduling spec: booking requires a completed, non-escalated intake in the service area.</summary>
public sealed class BookingGuardTests
{
    private static readonly string Workflows = Path.Combine(AppContext.BaseDirectory, "workflows");

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Workflows, "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Workflows, "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    private static TradeDefinition Definition(string trade, TenantTradeConfiguration? configuration = null)
    {
        var (definition, errors) = EffectiveDefinitionBuilder.Build(Registry.Value.GetLatest(trade)!, configuration);
        Assert.Empty(errors);
        return definition!;
    }

    private static (IntakeState State, CategoryDefinition? Category) Session(TradeDefinition definition, string category, string? statement, params SubmittedAnswer[] answers)
    {
        var state = IntakeEngine.Apply(new IntakeOfferings([definition], [.. Registry.Value.Latest]), Rules.Value, IntakeState.Empty,
            new IntakeUpdate(statement, answers, CategoryHint: category)).State;
        return (state, definition.Categories.FirstOrDefault(c => c.Id == state.CategoryId));
    }

    private static SubmittedAnswer A(string question, object value) =>
        new(question, value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)value));

    private static readonly SubmittedAnswer[] CompleteDrip =
        [A("leak_location", "under_sink"), A("water_flowing_now", false), A("started_when", "yesterday")];

    private static BookingRefusal? Check((IntakeState State, CategoryDefinition? Category) session) =>
        BookingGuard.CheckIntake(session.State, session.Category, Rules.Value);

    // --- intake pre-conditions ---

    [Fact]
    public void Complete_bookable_intake_is_allowed() =>
        Assert.Null(Check(Session(Definition("plumbing"), "active_leak", null, CompleteDrip)));

    [Fact]
    public void Incomplete_intake_is_refused_and_names_the_next_question()
    {
        var refusal = Check(Session(Definition("plumbing"), "active_leak", null, A("leak_location", "ceiling")));

        Assert.Equal("water_flowing_now", Assert.IsType<RefusedIntakeIncomplete>(refusal).NextQuestion.Id);
    }

    [Fact]
    public void Unanswered_tenant_booking_question_is_refused()
    {
        var definition = Definition("plumbing", new TenantTradeConfiguration("plumbing",
            ExtraBookingQuestions: [new ExtraBookingQuestion("extra_gate_code", "Is there a gate code?", AnswerType.Text, true)]));

        var refusal = Check(Session(definition, "active_leak", null, CompleteDrip));

        Assert.Equal("extra_gate_code", Assert.IsType<RefusedIntakeIncomplete>(refusal).NextQuestion.Id);
    }

    [Fact]
    public void Lead_only_category_is_not_bookable()
    {
        var definition = Definition("hvac", new TenantTradeConfiguration("hvac",
            BookingPolicyOverrides: new Dictionary<string, BookingPolicy> { ["airflow"] = BookingPolicy.CaptureLead }));

        var refusal = Check(Session(definition, "airflow", null,
            A("mode", "cooling"), A("equipment_running", true), A("vent_air_temp", "cool_but_weak"), A("airflow_scope", "one_room")));

        Assert.Equal(BookingPolicy.CaptureLead, Assert.IsType<RefusedNotBookable>(refusal).NextAction);
    }

    [Fact]
    public void Unidentified_problem_is_refused() =>
        Assert.IsType<RefusedProblemNotIdentified>(BookingGuard.CheckIntake(IntakeState.Empty, null, Rules.Value));

    [Fact]
    public void Escalated_session_is_refused_with_the_script_even_when_intake_is_complete()
    {
        // Complete, bookable intake, then escalated for electrical arcing.
        var (state, category) = Session(Definition("electrical"), "dead_outlets", null,
            A("scope", "several_outlets"), A("breaker_tripped", "no"), A("started_when", "today"), A("sparks_or_burning", true));

        var refusal = Assert.IsType<RefusedForSafety>(BookingGuard.CheckIntake(state, category, Rules.Value));

        Assert.Equal("electrical_arcing", refusal.RuleId);
        Assert.Equal(Rules.Value.Scripts["arcing_stay_away"], refusal.Script);
    }

    // --- service area ---

    private static readonly BusinessProfile Profile = new("Main Street Plumbing", "America/Chicago", [], "Springfield",
        ["62701", "62702"], "Hi", "", "", ["plumbing"]);

    [Theory]
    [InlineData("1 Main St, Springfield, IL 62701")]
    [InlineData("1 Main St, Springfield IL 62702-1234")]
    [InlineData("62701")]
    public void Address_in_a_serviced_postal_code_is_allowed(string address) =>
        Assert.Null(BookingGuard.CheckServiceArea(Profile, address));

    [Fact]
    public void Address_outside_the_service_area_is_refused() =>
        Assert.Equal("90210", Assert.IsType<RefusedOutsideServiceArea>(
            BookingGuard.CheckServiceArea(Profile, "9 Rodeo Dr, Beverly Hills, CA 90210")).PostalCode);

    [Fact]
    public void Number_that_only_contains_a_serviced_code_is_not_accepted_as_that_code() =>
        // "627011" is not 62701 and not a ZIP code at all, so the caller is asked for a postal code.
        Assert.IsType<RefusedPostalCodeMissing>(BookingGuard.CheckServiceArea(Profile, "1 Main St 627011"));

    [Theory]
    [InlineData("1 Main St, Springfield")]
    [InlineData("")]
    [InlineData(null)]
    public void Address_without_a_postal_code_is_refused(string? address) =>
        Assert.IsType<RefusedPostalCodeMissing>(BookingGuard.CheckServiceArea(Profile, address));

    [Fact]
    public void Profile_without_serviced_postal_codes_has_no_area_restriction() =>
        Assert.Null(BookingGuard.CheckServiceArea(Profile with { ServicedPostalCodes = [] }, "9 Rodeo Dr, CA 90210"));
}
