using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Validation;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Workflows;

/// <summary>trade-intake spec: "Tenants customise workflows within platform limits", on the shipped definitions.</summary>
public sealed class EffectiveDefinitionBuilderTests
{
    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "workflows", "trades"))));

    private static TradeDefinition Plumbing => Registry.Value.GetLatest("plumbing")!;

    private static TradeDefinition Hvac => Registry.Value.GetLatest("hvac")!;

    private static ExtraBookingQuestion GateCode(bool required = true) =>
        new("extra_gate_code", "Is there a gate code?", AnswerType.Text, required);

    private static TradeDefinition Valid(TradeDefinition platform, TenantTradeConfiguration? configuration)
    {
        var (definition, errors) = EffectiveDefinitionBuilder.Build(platform, configuration);
        Assert.Empty(errors);
        return definition!;
    }

    private static ValidationError Rejected(TradeDefinition platform, TenantTradeConfiguration configuration)
    {
        var (definition, errors) = EffectiveDefinitionBuilder.Build(platform, configuration);
        Assert.Null(definition);
        return Assert.Single(errors);
    }

    private static CategoryDefinition Category(TradeDefinition definition, string id) => definition.Categories.Single(c => c.Id == id);

    [Fact]
    public void No_configuration_means_the_platform_definition() =>
        Assert.Same(Plumbing, Valid(Plumbing, null));

    [Fact]
    public void Empty_configuration_changes_nothing() =>
        Assert.Equal(
            Plumbing.Categories.Select(c => (c.Id, c.BookingPolicy, c.Questions.Count)),
            Valid(Plumbing, new("plumbing")).Categories.Select(c => (c.Id, c.BookingPolicy, c.Questions.Count)));

    // --- categories ---

    [Fact]
    public void Disabled_categories_are_removed()
    {
        var effective = Valid(Plumbing, new("plumbing", EnabledCategories: ["active_leak", "clogged_drain"]));

        Assert.Equal(["active_leak", "clogged_drain"], effective.Categories.Select(c => c.Id));
    }

    [Fact]
    public void Unknown_enabled_category_is_rejected() =>
        Assert.Equal("enabledCategories", Rejected(Plumbing, new("plumbing", EnabledCategories: ["roof_leak"])).Field);

    [Fact]
    public void Enabling_no_categories_is_rejected() =>
        Assert.Equal("enabledCategories", Rejected(Plumbing, new("plumbing", EnabledCategories: [])).Field);

    // --- booking policy (spec: "Lead-only category") ---

    [Fact]
    public void Booking_policy_override_makes_a_category_lead_only()
    {
        var effective = Valid(Hvac, new("hvac", BookingPolicyOverrides: new Dictionary<string, BookingPolicy>
        {
            ["unusual_noise_odor"] = BookingPolicy.CaptureLead,
        }));

        Assert.Equal(BookingPolicy.CaptureLead, Category(effective, "unusual_noise_odor").BookingPolicy);
        Assert.Equal(BookingPolicy.OfferBooking, Category(effective, "not_cooling").BookingPolicy);
    }

    [Fact]
    public void Override_for_unknown_category_is_rejected() =>
        Assert.Equal("bookingPolicyOverrides.roof_leak", Rejected(Plumbing, new("plumbing",
            BookingPolicyOverrides: new Dictionary<string, BookingPolicy> { ["roof_leak"] = BookingPolicy.Handoff })).Field);

    [Fact]
    public void Override_for_disabled_category_is_rejected() =>
        Assert.Contains("not enabled", Rejected(Plumbing, new("plumbing",
            EnabledCategories: ["active_leak"],
            BookingPolicyOverrides: new Dictionary<string, BookingPolicy> { ["sewer"] = BookingPolicy.Handoff })).Message);

    // --- questions (spec: "Tenant cannot remove a safety question") ---

    [Fact]
    public void Disabling_the_gas_odor_screening_question_is_rejected()
    {
        var error = Rejected(Hvac, new("hvac", DisabledQuestions: ["gas_odor"]));

        Assert.Equal("disabledQuestions", error.Field);
        Assert.Contains("safety screening question", error.Message);
    }

    [Theory]
    [InlineData("near_electrical")]
    [InlineData("water_flowing_now")]
    public void Disabling_any_safety_question_is_rejected(string question) =>
        Assert.Contains("safety", Rejected(Plumbing, new("plumbing", DisabledQuestions: [question])).Message);

    [Fact]
    public void Disabling_a_platform_required_question_is_rejected() =>
        Assert.Contains("required by the platform", Rejected(Plumbing, new("plumbing", DisabledQuestions: ["leak_location"])).Message);

    [Fact]
    public void Disabling_an_optional_question_removes_it_and_its_summary_field()
    {
        var category = Category(Valid(Plumbing, new("plumbing", DisabledQuestions: ["heater_age"])), "water_heater");

        Assert.DoesNotContain(category.Questions, q => q.Id == "heater_age");
        Assert.DoesNotContain("heater_age", category.SummaryFields);
    }

    [Fact]
    public void Disabling_an_unknown_question_is_rejected() =>
        Assert.Contains("not a question", Rejected(Plumbing, new("plumbing", DisabledQuestions: ["gate"])).Message);

    // --- extra booking questions (spec: "Tenant-specific booking requirement") ---

    [Fact]
    public void Extra_booking_question_is_asked_last_in_booking_categories()
    {
        var effective = Valid(Plumbing, new("plumbing", ExtraBookingQuestions: [GateCode()]));

        Assert.All(effective.Categories, c =>
        {
            var last = c.Questions[^1];
            Assert.Equal(("extra_gate_code", "Is there a gate code?", true, false), (last.Id, last.Text, last.Required, last.SafetyRelevant));
        });
    }

    [Fact]
    public void Extra_booking_question_is_not_added_to_lead_only_categories()
    {
        var effective = Valid(Hvac, new("hvac",
            BookingPolicyOverrides: new Dictionary<string, BookingPolicy> { ["unusual_noise_odor"] = BookingPolicy.CaptureLead },
            ExtraBookingQuestions: [GateCode()]));

        Assert.DoesNotContain(Category(effective, "unusual_noise_odor").Questions, q => q.Id == "extra_gate_code");
        Assert.Contains(Category(effective, "not_cooling").Questions, q => q.Id == "extra_gate_code");
    }

    [Fact]
    public void Platform_definition_is_not_changed_by_a_tenant_configuration()
    {
        Valid(Plumbing, new("plumbing", ExtraBookingQuestions: [GateCode()]));

        Assert.DoesNotContain(Plumbing.Categories.SelectMany(c => c.Questions), q => q.Id == "extra_gate_code");
    }

    [Fact]
    public void More_than_three_extra_questions_are_rejected() =>
        Assert.Contains("At most 3", Rejected(Plumbing, new("plumbing", ExtraBookingQuestions:
        [
            GateCode() with { Id = "extra_a" }, GateCode() with { Id = "extra_b" },
            GateCode() with { Id = "extra_c" }, GateCode() with { Id = "extra_d" },
        ])).Message);

    [Fact]
    public void Over_long_extra_question_is_rejected() =>
        Assert.Contains("at most 200", Rejected(Plumbing, new("plumbing",
            ExtraBookingQuestions: [GateCode() with { Text = new string('x', 201) }])).Message);

    [Fact]
    public void Choice_extra_question_is_rejected() =>
        Assert.Contains("text or boolean", Rejected(Plumbing, new("plumbing",
            ExtraBookingQuestions: [GateCode() with { Type = AnswerType.Choice }])).Message);

    [Theory]
    [InlineData("gate_code")]       // no prefix
    [InlineData("leak_location")]   // a platform question
    public void Extra_question_ids_must_use_the_prefix(string id) =>
        Assert.Contains("extra_", Rejected(Plumbing, new("plumbing", ExtraBookingQuestions: [GateCode() with { Id = id }])).Message);

    [Fact]
    public void Duplicate_extra_question_ids_are_rejected() =>
        Assert.Contains("more than once", Rejected(Plumbing, new("plumbing", ExtraBookingQuestions: [GateCode(), GateCode()])).Message);

    [Fact]
    public void Extra_question_with_unsafe_instruction_fails_the_content_rules()
    {
        var error = Rejected(Plumbing, new("plumbing", EnabledCategories: ["active_leak"],
            ExtraBookingQuestions: [GateCode() with { Text = "Can you reset the water heater before we arrive?" }]));

        Assert.Equal("extraBookingQuestions", error.Field);
        Assert.Contains("Content rule violation", error.Message);
    }

    [Fact]
    public void Configuration_for_another_trade_is_rejected() =>
        Assert.Equal("trade", Rejected(Plumbing, new("hvac")).Field);

    [Fact]
    public void Demo_seed_configurations_are_valid()
    {
        var seed = DispatchAi.Infrastructure.Seeding.TenantSeeder.Load(Path.Combine(RepositoryRoot(), "seed", "demo-tenant.json"));

        Assert.All(seed.TradeConfigurations!, c => Valid(Registry.Value.GetLatest(c.Trade)!, c));
    }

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
}
