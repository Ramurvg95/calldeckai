using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Workflows;

/// <summary>
/// The shipped definitions in <c>workflows/trades/</c>: they load (which includes every structural, reference and
/// content-rule check) and contain the categories the trade-intake spec requires.
/// </summary>
public sealed class PlatformDefinitionTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(RepositoryRoot(), "workflows", "trades"))));

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DispatchAi.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (DispatchAi.slnx) not found.");
    }

    private static TradeDefinition Trade(string trade) => Registry.Value.GetLatest(trade) ?? throw new Xunit.Sdk.XunitException($"No {trade} definition.");

    private static QuestionDefinition Question(string trade, string category, string question) =>
        Trade(trade).Categories.Single(c => c.Id == category).Questions.Single(q => q.Id == question);

    [Fact]
    public void All_definitions_load_and_pass_validation() =>
        Assert.Equal(["electrical", "hvac", "plumbing"], Registry.Value.KnownTrades.Order());

    [Fact]
    public void The_copy_next_to_the_binaries_loads_too() =>
        Assert.Equal(3, TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades")).Count);

    [Fact]
    public void Plumbing_categories() =>
        Assert.Equal(
            ["active_leak", "clogged_drain", "low_water_pressure", "water_heater", "fixture", "pipe_damage", "sewer"],
            Trade("plumbing").Categories.Select(c => c.Id));

    [Fact]
    public void Hvac_categories() =>
        Assert.Equal(
            ["not_cooling", "not_heating", "system_not_starting", "unusual_noise_odor", "airflow", "thermostat_symptoms", "intermittent_operation"],
            Trade("hvac").Categories.Select(c => c.Id));

    [Fact]
    public void Electrical_categories() =>
        Assert.Equal(
            ["breaker_tripping", "flickering_lights", "dead_outlets", "power_loss", "overheating_equipment", "sparks_burning_smell", "wiring_issue"],
            Trade("electrical").Categories.Select(c => c.Id));

    [Fact]
    public void Every_question_and_label_passes_the_content_rules()
    {
        var texts = Registry.Value.Latest
            .SelectMany(d => d.Categories)
            .SelectMany(c => c.Questions.Select(q => q.Text).Append(c.Label));

        Assert.All(texts, text => Assert.Empty(ContentRules.FindUnsafeInstructions(text)));
    }

    // --- structure later milestones rely on (trade-intake and call-safety specs) ---

    [Fact]
    public void Plumbing_leak_asks_near_electrical_only_when_water_is_flowing()
    {
        var category = Trade("plumbing").Categories.Single(c => c.Id == "active_leak");
        var ids = category.Questions.Select(q => q.Id).ToList();

        Assert.True(ids.IndexOf("leak_location") < ids.IndexOf("near_electrical"));
        Assert.True(ids.IndexOf("water_flowing_now") < ids.IndexOf("near_electrical"));
        Assert.Equal(new EqCondition("water_flowing_now", AnswerValue.Of(true)), category.Questions[ids.IndexOf("near_electrical")].When);
    }

    [Theory]
    [InlineData("not_heating")]
    [InlineData("system_not_starting")]
    [InlineData("unusual_noise_odor")]
    [InlineData("airflow")]
    [InlineData("intermittent_operation")]
    public void Hvac_gas_odor_screening_comes_right_after_fuel(string category)
    {
        var ids = Trade("hvac").Categories.Single(c => c.Id == category).Questions.Select(q => q.Id).ToList();

        Assert.Equal(ids.IndexOf("fuel") + 1, ids.IndexOf("gas_odor"));
        Assert.True(Question("hvac", category, "gas_odor").SafetyRelevant);
    }

    [Fact]
    public void Electrical_flicker_asks_scope_first() =>
        Assert.Equal("scope", Trade("electrical").Categories.Single(c => c.Id == "flickering_lights").Questions[0].Id);

    [Theory]
    [InlineData("plumbing", "active_leak", "water_flowing_now")]
    [InlineData("plumbing", "active_leak", "near_electrical")]
    [InlineData("plumbing", "water_heater", "gas_odor")]
    [InlineData("hvac", "not_heating", "gas_odor")]
    [InlineData("hvac", "not_heating", "co_alarm")]
    [InlineData("electrical", "dead_outlets", "sparks_or_burning")]
    [InlineData("electrical", "wiring_issue", "exposed_wiring")]
    public void Safety_screening_questions_are_marked_safety_relevant(string trade, string category, string question) =>
        Assert.True(Question(trade, category, question).SafetyRelevant);

    [Fact]
    public void Every_electrical_category_screens_for_sparks_or_burning() =>
        Assert.All(Trade("electrical").Categories, c => Assert.Contains(c.Questions, q => q.Id == "sparks_or_burning"));
}
