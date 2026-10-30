using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>
/// Trade-specific question flows through the shipped definitions (trade-intake spec: plumbing, HVAC and electrical
/// follow-ups). Each test plays a caller turn by turn and checks which questions the engine asks, and in what order.
/// </summary>
public sealed class TradeFlowTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    private static CategoryDefinition Category(string trade, string id) =>
        Registry.Value.GetLatest(trade)!.Categories.Single(c => c.Id == id);

    private static SubmittedAnswer A(string question, bool value) => new(question, AnswerValue.Of(value));

    private static SubmittedAnswer A(string question, string value) => new(question, AnswerValue.Of(value));

    private static string NextQuestion(CategoryDefinition category, params SubmittedAnswer[] answers) =>
        Assert.IsType<AskResult>(IntakeEngine.Apply(category, IntakeState.Empty, new IntakeUpdate(null, answers)).Result).Question.Id;

    /// <summary>
    /// Plays a whole intake: starts from <paramref name="given"/>, then answers each asked question from
    /// <paramref name="script"/> (or with a neutral default) until intake completes. Returns the questions asked.
    /// </summary>
    private static List<string> Walk(CategoryDefinition category, IReadOnlyDictionary<string, AnswerValue> script, params SubmittedAnswer[] given)
    {
        var asked = new List<string>();
        var (state, result) = IntakeEngine.Apply(category, IntakeState.Empty, new IntakeUpdate(null, given));

        while (result is AskResult ask)
        {
            Assert.True(asked.Count < 30, "The flow did not complete.");
            asked.Add(ask.Question.Id);
            var value = script.TryGetValue(ask.Question.Id, out var scripted) ? scripted : DefaultAnswer(ask.Question);
            (state, result) = IntakeEngine.Apply(category, state, new IntakeUpdate(null, [new SubmittedAnswer(ask.Question.Id, value)]));
        }

        Assert.IsType<CompleteResult>(result);
        return asked;
    }

    private static AnswerValue DefaultAnswer(QuestionDefinition question) => question.Type switch
    {
        AnswerType.Boolean => AnswerValue.Of(false),
        AnswerType.Choice => AnswerValue.Of(question.Options[0]),
        _ => AnswerValue.Of("yesterday"),
    };

    private static Dictionary<string, AnswerValue> Script(params (string Question, object Value)[] answers) =>
        answers.ToDictionary(
            a => a.Question,
            a => a.Value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)a.Value));

    // ===== Plumbing: "Plumbing follow-ups depend on leak details" =====

    [Fact]
    public void Plumbing_active_flow_triggers_the_electrical_proximity_follow_up() =>
        Assert.Equal("near_electrical",
            NextQuestion(Category("plumbing", "active_leak"), A("leak_location", "ceiling"), A("water_flowing_now", true)));

    [Fact]
    public void Plumbing_slow_drip_skips_the_electrical_proximity_follow_up()
    {
        var asked = Walk(Category("plumbing", "active_leak"), Script(),
            A("leak_location", "under_sink"), A("water_flowing_now", false));

        Assert.DoesNotContain("near_electrical", asked);
        Assert.Equal(["started_when"], asked);
    }

    [Fact]
    public void Plumbing_leak_asks_location_and_flow_before_completing()
    {
        var asked = Walk(Category("plumbing", "active_leak"), Script(("leak_location", "ceiling"), ("water_flowing_now", true)));

        Assert.Equal(["leak_location", "water_flowing_now", "near_electrical", "started_when"], asked);
    }

    [Theory]
    [InlineData("pipe_damage")]
    [InlineData("water_heater")]
    public void Other_plumbing_categories_ask_about_electrical_proximity_only_when_water_flows(string category)
    {
        var script = Script(("heater_symptom", "leaking"));

        var flowing = Walk(Category("plumbing", category), new Dictionary<string, AnswerValue>(script) { ["water_flowing_now"] = AnswerValue.Of(true) });
        var notFlowing = Walk(Category("plumbing", category), new Dictionary<string, AnswerValue>(script) { ["water_flowing_now"] = AnswerValue.Of(false) });

        Assert.Contains("near_electrical", flowing);
        Assert.DoesNotContain("near_electrical", notFlowing);
    }

    // ===== HVAC: "HVAC follow-ups depend on heating or cooling" =====

    private static readonly string[] HeatingFollowUps = ["fuel", "gas_odor", "co_alarm", "air_from_vents"];

    [Fact]
    public void Hvac_cooling_branch_asks_about_vent_air_and_no_furnace_question()
    {
        var category = Category("hvac", "airflow");

        Assert.Equal("vent_air_temp", NextQuestion(category, A("mode", "cooling"), A("equipment_running", true)));

        var asked = Walk(category, Script(), A("mode", "cooling"), A("equipment_running", true));
        Assert.Equal("vent_air_temp", asked[0]);
        Assert.Empty(asked.Intersect(HeatingFollowUps));
    }

    [Fact]
    public void Hvac_not_cooling_asks_about_vent_air_when_the_system_runs() =>
        Assert.Equal("vent_air_temp", NextQuestion(Category("hvac", "not_cooling"), A("equipment_running", true)));

    [Theory]
    [InlineData("system_not_starting")]
    [InlineData("unusual_noise_odor")]
    [InlineData("airflow")]
    [InlineData("intermittent_operation")]
    public void Hvac_heating_with_gas_asks_the_gas_odour_screening_first(string category) =>
        Assert.Equal("gas_odor", NextQuestion(Category("hvac", category), A("mode", "heating"), A("fuel", "gas")));

    [Fact]
    public void Hvac_not_heating_with_gas_asks_the_gas_odour_screening_first() =>
        Assert.Equal("gas_odor", NextQuestion(Category("hvac", "not_heating"), A("fuel", "gas")));

    [Fact]
    public void Hvac_heating_walk_screens_gas_before_any_other_follow_up()
    {
        var asked = Walk(Category("hvac", "airflow"), Script(("mode", "heating"), ("fuel", "gas"), ("equipment_running", true)));

        Assert.Equal(["mode", "fuel", "gas_odor", "co_alarm"], asked.Take(4));
        Assert.Contains("air_from_vents", asked);
        Assert.DoesNotContain("vent_air_temp", asked);
    }

    [Fact]
    public void Hvac_electric_heating_skips_gas_and_carbon_monoxide_screening()
    {
        var asked = Walk(Category("hvac", "not_heating"), Script(("fuel", "electric")));

        Assert.DoesNotContain("gas_odor", asked);
        Assert.DoesNotContain("co_alarm", asked);
    }

    [Fact]
    public void Hvac_unsure_fuel_is_screened_for_gas_conservatively() =>
        Assert.Equal("gas_odor", NextQuestion(Category("hvac", "not_heating"), A("fuel", "not_sure")));

    // ===== Electrical: "Electrical questions ask only about observable symptoms" =====

    [Fact]
    public void Electrical_flicker_asks_one_room_or_whole_home_first()
    {
        var category = Category("electrical", "flickering_lights");

        Assert.Equal("scope", NextQuestion(category));
        Assert.Equal(["one_room", "several_rooms", "whole_home"], category.Questions[0].Options);
    }

    [Fact]
    public void Electrical_single_dead_outlet_asks_about_the_breaker_only_after_other_outlets_are_dead()
    {
        var category = Category("electrical", "dead_outlets");

        var othersFine = Walk(category, Script(("others_nearby_dead", false)), A("scope", "single_outlet"));
        Assert.Contains("others_nearby_dead", othersFine);
        Assert.DoesNotContain("breaker_tripped", othersFine);

        var othersDead = Walk(category, Script(("others_nearby_dead", true)), A("scope", "single_outlet"));
        Assert.True(othersDead.IndexOf("others_nearby_dead") < othersDead.IndexOf("breaker_tripped"));
    }

    [Fact]
    public void Electrical_several_dead_outlets_make_the_breaker_question_relevant_straight_away()
    {
        var asked = Walk(Category("electrical", "dead_outlets"), Script(), A("scope", "several_outlets"));

        Assert.Contains("breaker_tripped", asked);
        Assert.DoesNotContain("others_nearby_dead", asked);
    }

    [Fact]
    public void Electrical_breaker_question_is_not_asked_where_it_is_irrelevant()
    {
        var categories = new[] { "flickering_lights", "power_loss", "overheating_equipment", "sparks_burning_smell", "wiring_issue" };

        Assert.All(categories, c => Assert.DoesNotContain("breaker_tripped", Walk(Category("electrical", c), Script())));
    }

    [Fact]
    public void Every_electrical_flow_screens_for_sparks_or_burning() =>
        Assert.All(Registry.Value.GetLatest("electrical")!.Categories, c => Assert.Contains("sparks_or_burning", Walk(c, Script())));

    // ===== All trades =====

    [Fact]
    public void Every_category_of_every_trade_completes_and_never_repeats_a_question() =>
        Assert.All(Registry.Value.Latest.SelectMany(d => d.Categories), category =>
        {
            var asked = Walk(category, Script());
            Assert.Equal(asked.Count, asked.Distinct().Count());
        });
}
