using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Safety;

/// <param name="Script">The rule's fixed script, read to the caller verbatim.</param>
public sealed record SafetyMatch(SafetyRule Rule, string Script);

/// <summary>
/// Checks what the caller said and answered against the platform safety rules (call-safety spec, design D16).
/// Pure and deterministic: no model judgement, no storage, so it works even when the database is down. Rules are
/// checked in file order and the first match wins.
/// </summary>
public static partial class SafetyScreen
{
    /// <param name="statement">What the caller said this turn (or a whole transcript, after the call).</param>
    /// <param name="answers">Every answer known for the call, recorded or just submitted.</param>
    public static SafetyMatch? Screen(SafetyRuleSet rules, string? statement, IReadOnlyDictionary<string, Answer> answers)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(answers);

        foreach (var rule in rules.Rules)
        {
            if (Fires(rule.Triggers, statement, answers))
            {
                return new SafetyMatch(rule, rules.Scripts[rule.ScriptId]);
            }
        }

        return null;
    }

    private static bool Fires(SafetyTriggers triggers, string? statement, IReadOnlyDictionary<string, Answer> answers) =>
        triggers.Phrases.Any(p => SaysUnnegated(statement, p))
        || triggers.CooccurringPhrases.Any(c => c.Groups.All(group => group.Any(p => SaysUnnegated(statement, p))))
        || (triggers.Answers is { } condition && ConditionEvaluator.Evaluate(condition, answers));

    /// <summary>
    /// True if the statement contains the phrase at least once without a negation directly before it. Found on a real
    /// test call: "No sparks or burning smell", the answer to the safety question, escalated for arcing. A match is
    /// negated only if a negation word ("no", "not", "never", "without", "don't", …) is among the three words before it
    /// in the same clause, with no word of doubt ("sure", "know", "think", "doubt", …) in between. Clauses end at . , ; ! ? and
    /// at "but", "though", "although", "except". Everything else still fires, so a false alarm stays more likely than a
    /// missed danger (design D16): "No, there are sparks", "no smoke but I smell gas" and "I'm not sure if it's
    /// sparking" all escalate.
    /// </summary>
    public static bool SaysUnnegated(string? statement, string phrase)
    {
        if (!PhraseMatcher.Contains(statement, phrase))
        {
            return false;
        }

        foreach (var clause in Clauses().Split(statement!.Replace('\u2019', '\'')))
        {
            var words = Words().Matches(clause.ToLowerInvariant()).Select(m => m.Value).ToList();
            var target = Words().Matches(phrase.ToLowerInvariant()).Select(m => m.Value).ToList();
            for (var i = 0; i + target.Count <= words.Count; i++)
            {
                if (words.Skip(i).Take(target.Count).SequenceEqual(target) && !NegatedBefore(words, i))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool NegatedBefore(List<string> words, int start)
    {
        for (var j = start - 1; j >= Math.Max(0, start - 3); j--)
        {
            if (Doubt.Contains(words[j]))
            {
                return false; // "not sure if it's sparking" is doubt, not a denial
            }

            if (IsNegation(words[j]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNegation(string word) =>
        Negations.Contains(word) || word.EndsWith("n't", StringComparison.Ordinal) || ContractedNegations.Contains(word);

    private static readonly HashSet<string> Negations = new(StringComparer.Ordinal) { "no", "not", "never", "without", "none", "nothing", "neither", "nor", "cannot" };

    // Speech-to-text often drops the apostrophe.
    private static readonly HashSet<string> ContractedNegations = new(StringComparer.Ordinal)
    {
        "dont", "doesnt", "didnt", "isnt", "arent", "wasnt", "werent", "havent", "hasnt", "hadnt", "cant", "wont", "couldnt",
    };

    private static readonly HashSet<string> Doubt = new(StringComparer.Ordinal) { "sure", "know", "certain", "think", "if", "whether", "maybe", "unsure", "doubt", "question" };

    [System.Text.RegularExpressions.GeneratedRegex(@"[.,;!?]|\b(?:but|though|although|except)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Clauses();

    [System.Text.RegularExpressions.GeneratedRegex(@"[a-z0-9]+(?:'[a-z]+)?")]
    private static partial System.Text.RegularExpressions.Regex Words();
}
