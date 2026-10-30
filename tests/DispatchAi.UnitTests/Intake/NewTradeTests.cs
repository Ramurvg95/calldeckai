using System.Text.RegularExpressions;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>
/// trade-intake spec, "New trade added without orchestration code changes": a test-only definition is placed in the
/// definitions folder next to the platform ones, and the same loader, safety rules and engine run it.
/// </summary>
public sealed class NewTradeTests : IDisposable
{
    private readonly string _folder;
    private readonly TradeDefinitionRegistry _registry;
    private readonly SafetyRuleSet _rules;

    public NewTradeTests()
    {
        // The definitions folder as the app would see it: the shipped trades plus the fixture.
        _folder = Directory.CreateTempSubdirectory("dispatch-new-trade-").FullName;
        var shipped = Path.Combine(AppContext.BaseDirectory, "workflows", "trades");
        foreach (var file in Directory.GetFiles(shipped, "*.json"))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }

        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "workflows", "test-trade.v1.json"), Path.Combine(_folder, "test-trade.v1.json"));

        _registry = new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(_folder));
        _rules = SafetyRulesLoader.Load(
            Path.Combine(AppContext.BaseDirectory, "workflows", "safety-rules.v1.json"),
            SafetyRulesLoader.SafetyQuestions(_registry.All),
            requireReview: false);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private IntakeOfferings TestTradeOnly() => new([_registry.GetLatest("test-trade")!], [.. _registry.Latest]);

    private (IntakeState State, IntakeResult Result) Turn(IntakeOfferings offering, IntakeState state, string? statement, params SubmittedAnswer[] answers) =>
        IntakeEngine.Apply(offering, _rules, state, new IntakeUpdate(statement, answers));

    [Fact]
    public void The_new_trade_loads_alongside_the_platform_trades() =>
        Assert.Equal(["electrical", "hvac", "plumbing", "test-trade"], _registry.KnownTrades.Order());

    [Fact]
    public void The_engine_asks_the_new_definitions_questions()
    {
        var offering = TestTradeOnly();

        var (state, result) = Turn(offering, IntakeState.Empty, "My widget stopped working");
        Assert.Equal(("test-trade", "widget_broken"), (state.Trade, state.CategoryId));
        Assert.Equal("widget_color", Assert.IsType<AskResult>(result).Question.Id);

        (state, result) = Turn(offering, state, "it's blue", new SubmittedAnswer("widget_color", AnswerValue.Of("blue")));
        Assert.Equal("widget_spinning", Assert.IsType<AskResult>(result).Question.Id);

        // Its own condition: spin_speed only applies while the widget spins.
        (state, result) = Turn(offering, state, "yes", new SubmittedAnswer("widget_spinning", AnswerValue.Of(true)));
        Assert.Equal("spin_speed", Assert.IsType<AskResult>(result).Question.Id);

        (state, result) = Turn(offering, state, "really fast", new SubmittedAnswer("spin_speed", AnswerValue.Of("fast")));

        // Its own urgency rule and booking policy.
        var complete = Assert.IsType<CompleteResult>(result);
        Assert.Equal((BookingPolicy.CaptureLead, UrgencyLevel.Urgent), (complete.Next, complete.Urgency));

        var summary = SummaryBuilder.Build(state, _registry.GetLatest("test-trade"));
        Assert.Equal("Broken widget", summary.CategoryLabel);
        Assert.Equal(["widget_notes"], summary.UnansweredOptional);
        Assert.StartsWith("Customer reports broken widget (test-trade)", summary.TechnicianSummary);
    }

    [Fact]
    public void Its_second_category_is_classified_too() =>
        Assert.Equal("noise_level", Assert.IsType<AskResult>(Turn(TestTradeOnly(), IntakeState.Empty, "my gizmo is noisy").Result).Question.Id);

    [Fact]
    public void Platform_trades_are_not_offered_to_a_test_trade_only_business() =>
        Assert.IsType<NotOfferedResult>(Turn(TestTradeOnly(), IntakeState.Empty, "my kitchen drain is clogged").Result);

    [Fact]
    public void Platform_safety_rules_apply_to_the_new_trade() =>
        Assert.Equal("fire_smoke",
            Assert.IsType<SafetyEscalationResult>(Turn(TestTradeOnly(), IntakeState.Empty, "my widget is on fire").Result).RuleId);

    [Fact]
    public void Tenant_configuration_works_on_the_new_trade()
    {
        var (effective, errors) = EffectiveDefinitionBuilder.Build(_registry.GetLatest("test-trade")!, new TenantTradeConfiguration("test-trade",
            EnabledCategories: ["widget_broken"],
            BookingPolicyOverrides: new Dictionary<string, BookingPolicy> { ["widget_broken"] = BookingPolicy.OfferBooking }));

        Assert.Empty(errors);
        Assert.Equal(BookingPolicy.OfferBooking, Assert.Single(effective!.Categories).BookingPolicy);
    }

    /// <summary>
    /// Guards the claim behind this scenario: no production code names a trade, so a new trade never needs one.
    /// </summary>
    [Fact]
    public void No_production_code_names_a_trade()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "DispatchAi.slnx")))
        {
            root = root.Parent!;
        }

        var offenders = Directory.GetFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), "\"(plumbing|hvac|electrical)\""))
            .Select(f => Path.GetRelativePath(root.FullName, f))
            .ToList();

        Assert.Empty(offenders);
    }
}
