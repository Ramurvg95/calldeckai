using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Seeding;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Intake;

/// <summary>
/// Keeps docs/manual-e2e-test.md honest (task 10.1): each scripted call is played through the real intake engine and
/// safety rules, with the seeded demo business's configuration, and must produce exactly the question order and result
/// the document tells the tester to expect. If a definition changes, this fails and the script must be updated.
/// </summary>
public sealed class ManualE2eScriptTests
{
    private static readonly string Root = FindRoot();

    private static readonly Lazy<TradeDefinitionRegistry> Registry = new(() =>
        new TradeDefinitionRegistry(TradeDefinitionLoader.LoadDirectory(Path.Combine(Root, "workflows", "trades"))));

    private static readonly Lazy<SafetyRuleSet> Rules = new(() => SafetyRulesLoader.Load(
        Path.Combine(Root, "workflows", "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(Registry.Value.All), requireReview: false));

    /// <summary>The demo business as seeded: all three trades, with its trade configurations applied.</summary>
    private static readonly Lazy<IntakeOfferings> DemoBusiness = new(() =>
    {
        var seed = TenantSeeder.Load(Path.Combine(Root, "seed", "demo-tenant.json"));
        var offered = seed.Profile.EnabledTrades.Select(trade =>
        {
            var (definition, errors) = EffectiveDefinitionBuilder.Build(
                Registry.Value.GetLatest(trade)!, seed.TradeConfigurations?.FirstOrDefault(c => c.Trade == trade));
            Assert.Empty(errors);
            return definition!;
        }).ToList();
        return new IntakeOfferings(offered, [.. Registry.Value.Latest]);
    });

    private sealed record Played(IReadOnlyList<string> Asked, IntakeResult Final, IntakeState State);

    /// <summary>
    /// The caller's opening statement, then one answer per question the engine asks, exactly as a tester following
    /// the script would give them.
    /// </summary>
    private static Played Play(string opening, IReadOnlyDictionary<string, AnswerValue> answers)
    {
        var asked = new List<string>();
        var (state, result) = IntakeEngine.Apply(DemoBusiness.Value, Rules.Value, IntakeState.Empty, new IntakeUpdate(opening, []));

        while (result is AskResult ask)
        {
            Assert.True(asked.Count < 20, "The script did not finish.");
            asked.Add(ask.Question.Id);
            Assert.True(answers.ContainsKey(ask.Question.Id), $"The script has no answer for '{ask.Question.Id}'.");
            (state, result) = IntakeEngine.Apply(DemoBusiness.Value, Rules.Value, state,
                new IntakeUpdate($"(answer to {ask.Question.Id})", [new SubmittedAnswer(ask.Question.Id, answers[ask.Question.Id])]));
        }

        return new Played(asked, result, state);
    }

    private static Dictionary<string, AnswerValue> Answers(params (string Question, object Value)[] answers) =>
        answers.ToDictionary(a => a.Question, a => a.Value is bool b ? AnswerValue.Of(b) : AnswerValue.Of((string)a.Value));

    // Call 1: plumbing active leak, booked.
    [Fact]
    public void Call_1_plumbing_active_leak_is_urgent_and_offers_booking()
    {
        var played = Play("Hi, I have a leak in my kitchen ceiling.", Answers(
            ("leak_location", "ceiling"),
            ("water_flowing_now", true),
            ("near_electrical", false),
            ("started_when", "about an hour ago"),
            ("extra_access_notes", "no gate code")));

        Assert.Equal(("plumbing", "active_leak"), (played.State.Trade, played.State.CategoryId));
        // "ceiling" is in the first sentence: the location is recorded, not asked (call-flow-fixes F4).
        Assert.Equal(["water_flowing_now", "near_electrical", "started_when", "extra_access_notes"], played.Asked);
        Assert.Equal("ceiling", ((TextValue)played.State.Answers["leak_location"].Value!).Value);
        Assert.Equal((BookingPolicy.OfferBooking, UrgencyLevel.Urgent), Complete(played));
    }

    // Call 2: HVAC no heat, captured as a lead (the caller asks for a callback instead of booking).
    [Fact]
    public void Call_2_hvac_no_heat_completes_and_can_become_a_lead()
    {
        var played = Play("My heat isn't working and the house is cold.", Answers(
            ("fuel", "electric"),
            ("equipment_running", false),
            ("started_when", "since last night")));

        Assert.Equal(("hvac", "not_heating"), (played.State.Trade, played.State.CategoryId));
        Assert.Equal(["fuel", "equipment_running", "started_when"], played.Asked);
        Assert.Equal((BookingPolicy.OfferBooking, UrgencyLevel.Soon), Complete(played));
    }

    // Call 3: electrical flickering lights, booked.
    [Fact]
    public void Call_3_electrical_flicker_is_routine_and_offers_booking()
    {
        var played = Play("My lights keep flickering.", Answers(
            ("scope", "one_room"),
            ("sparks_or_burning", false),
            ("flicker_when", "when_an_appliance_starts"),
            ("started_when", "a few days ago")));

        Assert.Equal(("electrical", "flickering_lights"), (played.State.Trade, played.State.CategoryId));
        Assert.Equal(["scope", "sparks_or_burning", "flicker_when", "started_when"], played.Asked);
        Assert.Equal((BookingPolicy.OfferBooking, UrgencyLevel.Routine), Complete(played));
    }

    // Call 4: electrical sparking outlet, escalated for safety straight away.
    [Fact]
    public void Call_4_sparking_outlet_escalates_before_any_question()
    {
        var played = Play("There are sparks coming out of my bedroom outlet.", Answers());

        Assert.Empty(played.Asked);
        var escalation = Assert.IsType<SafetyEscalationResult>(played.Final);
        Assert.Equal("electrical_arcing", escalation.RuleId);
        Assert.Equal(Rules.Value.Scripts["arcing_stay_away"], escalation.Script);
        Assert.True(escalation.EndCall);

        // Asking to book afterwards changes nothing.
        var (_, again) = IntakeEngine.Apply(DemoBusiness.Value, Rules.Value, played.State, new IntakeUpdate("Can someone still come tomorrow?", []));
        Assert.Equal("electrical_arcing", Assert.IsType<SafetyEscalationResult>(again).RuleId);
    }

    private static (BookingPolicy Next, UrgencyLevel Urgency) Complete(Played played)
    {
        var complete = Assert.IsType<CompleteResult>(played.Final);
        return (complete.Next, complete.Urgency);
    }

    private static string FindRoot()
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
