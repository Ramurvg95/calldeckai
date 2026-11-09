using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Safety;
using DispatchAi.Infrastructure.Workflows;

namespace DispatchAi.UnitTests.Safety;

/// <summary>
/// Negated danger words (task 10.2, real call 3: "No sparks or burning smell" escalated for arcing). The real safety
/// rules are used. A denial directly before a phrase does not fire; anything else still does, because a false alarm
/// is preferred to a missed danger (design D16).
/// </summary>
public sealed class SafetyNegationTests
{
    private static readonly Lazy<SafetyRuleSet> Rules = new(() =>
    {
        var root = FindRoot();
        var definitions = TradeDefinitionLoader.LoadDirectory(Path.Combine(root, "workflows", "trades"));
        return SafetyRulesLoader.Load(Path.Combine(root, "workflows", "safety-rules.v1.json"), SafetyRulesLoader.SafetyQuestions(definitions), requireReview: false);
    });

    private static string? Escalates(string statement) => SafetyScreen.Screen(Rules.Value, statement, new Dictionary<string, Answer>())?.Rule.Id;

    [Theory]
    [InlineData("No. No sparks are burning smell.")] // the real call, as transcribed
    [InlineData("No sparks or burning smell.")]
    [InlineData("No, no sparks.")]
    [InlineData("I don't see any sparks.")]
    [InlineData("I dont see any sparks")]
    [InlineData("I don’t see any smoke.")]
    [InlineData("There's no smoke and no fire.")]
    [InlineData("Nothing is sparking, it just flickers.")]
    [InlineData("It's not smoking.")]
    [InlineData("I haven't noticed a burning smell.")]
    [InlineData("Never seen any sparks from it.")]
    [InlineData("No gas smell at all, it's electric heat.")]
    [InlineData("Nothing is coming out of the outlet, it just doesn't work.")]
    [InlineData("I pulled the plug out of the tub and it won't drain.")]
    public void A_denied_danger_does_not_escalate(string statement)
    {
        Assert.Null(Escalates(statement));
    }

    [Theory]
    [InlineData("There are sparks coming out of my bedroom outlet.", "electrical_arcing")]
    [InlineData("No, there are sparks.", "electrical_arcing")]
    [InlineData("No sparks, but there is a burning smell.", "electrical_arcing")]
    [InlineData("There's no smoke but I smell gas.", "gas_odor")]
    [InlineData("I'm not sure if it's sparking.", "electrical_arcing")]
    [InlineData("I don't know, maybe sparks?", "electrical_arcing")]
    [InlineData("I don't think so, it was sparking earlier.", "electrical_arcing")]
    [InlineData("It's not just flickering, it's sparking.", "electrical_arcing")]
    [InlineData("Not the lights. The outlet is smoking.", "fire_smoke")]
    [InlineData("No sparks. Now it smells like gas.", "gas_odor")]
    [InlineData("There is no doubt there is smoke.", "fire_smoke")]
    [InlineData("There's no question it's sparking.", "electrical_arcing")]
    // A known false alarm, accepted: the denial is more than three words before "smoke".
    [InlineData("I don't smell anything burning or any smoke.", "fire_smoke")]
    // Real call 4: speech-to-text heard "sparks" as "parts". Something coming out of an outlet escalates anyway.
    [InlineData("Parts coming out of my bedroom outlet", "electrical_arcing")]
    [InlineData("Something is shooting out of the socket", "electrical_arcing")]
    [InlineData("Stuff came out of the breaker box", "electrical_arcing")]
    public void Anything_but_a_direct_denial_still_escalates(string statement, string rule)
    {
        Assert.Equal(rule, Escalates(statement));
    }

    [Fact]
    public void A_safety_answer_still_escalates_whatever_the_words_say()
    {
        var answers = new Dictionary<string, Answer> { ["sparks_or_burning"] = Answer.Certain(AnswerValue.Of(true)) };

        Assert.Equal("electrical_arcing", SafetyScreen.Screen(Rules.Value, "No.", answers)?.Rule.Id);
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
