using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Safety;

/// <param name="Script">The rule's fixed script, read to the caller verbatim.</param>
public sealed record SafetyMatch(SafetyRule Rule, string Script);

/// <summary>
/// Checks what the caller said and answered against the platform safety rules (call-safety spec, design D16).
/// Pure and deterministic: no model judgement, no storage, so it works even when the database is down. Rules are
/// checked in file order and the first match wins.
/// </summary>
public static class SafetyScreen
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
        triggers.Phrases.Any(p => PhraseMatcher.Contains(statement, p))
        || triggers.CooccurringPhrases.Any(c => c.Groups.All(group => group.Any(p => PhraseMatcher.Contains(statement, p))))
        || (triggers.Answers is { } condition && ConditionEvaluator.Evaluate(condition, answers));
}
