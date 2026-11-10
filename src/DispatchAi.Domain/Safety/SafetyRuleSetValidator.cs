using System.Text.RegularExpressions;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Safety;

public static partial class SafetyRuleSetValidator
{
    /// <param name="safetyQuestions">
    /// Every question id defined by any trade, with whether it is marked <c>safetyRelevant</c> in all of them.
    /// Answer triggers may only use safety-relevant questions, which tenants cannot remove (trade-intake spec).
    /// </param>
    /// <returns>All problems found, as messages naming the rule or script.</returns>
    public static IReadOnlyList<string> Validate(SafetyRuleSet rules, IReadOnlyDictionary<string, bool> safetyQuestions)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var errors = new List<string>();

        if (rules.Version < 1)
        {
            errors.Add("The version must be 1 or greater.");
        }

        if (rules.Rules.Count == 0)
        {
            errors.Add("There are no rules.");
        }

        foreach (var duplicate in rules.Rules.GroupBy(r => r.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add($"Rule '{duplicate.Key}': the id is used more than once.");
        }

        foreach (var rule in rules.Rules)
        {
            ValidateRule(rule, rules.Scripts, safetyQuestions, message => errors.Add($"Rule '{rule.Id}': {message}"));
        }

        foreach (var (id, script) in rules.Scripts)
        {
            foreach (var problem in ScriptProblems(script))
            {
                errors.Add($"Script '{id}': {problem}");
            }
        }

        foreach (var unused in rules.Scripts.Keys.Except(rules.Rules.Select(r => r.ScriptId), StringComparer.Ordinal))
        {
            errors.Add($"Script '{unused}' is not used by any rule.");
        }

        errors.AddRange(KeyTermProblems(rules.KeyTerms, "keyTerms", required: true));
        return errors;
    }

    /// <summary>The most key terms sent to speech recognition in all (Deepgram suggests "the most important 20-50 terms").</summary>
    public const int MaxKeyTerms = 50;

    /// <summary>
    /// Key terms are 1–40 characters of letters, spaces, hyphens and apostrophes, starting with a letter, with no
    /// duplicates whatever their case (smoother-call-turns design S2).
    /// </summary>
    public static IReadOnlyList<string> KeyTermProblems(IReadOnlyList<string>? terms, string field, bool required)
    {
        var errors = new List<string>();
        if (terms is null || terms.Count == 0)
        {
            if (required)
            {
                errors.Add($"{field}: at least one key term is required.");
            }

            return errors;
        }

        if (terms.Count > MaxKeyTerms)
        {
            errors.Add($"{field}: at most {MaxKeyTerms} key terms are allowed (found {terms.Count}).");
        }

        foreach (var term in terms.Where(t => t is null || !KeyTermPattern().IsMatch(t)))
        {
            errors.Add($"{field}: '{term}' is not a key term (1-40 letters, spaces, hyphens or apostrophes, starting with a letter).");
        }

        foreach (var duplicate in terms.Where(t => t is not null).GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add($"{field}: '{duplicate.Key}' is listed more than once.");
        }

        return errors;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z '-]{0,39}$")]
    private static partial Regex KeyTermPattern();

    /// <summary>Rules without complete review metadata, which block startup outside Development (call-safety spec).</summary>
    public static IReadOnlyList<string> UnreviewedRules(SafetyRuleSet rules) =>
        [.. rules.Rules.Where(r => r.Review is null || !r.Review.IsComplete).Select(r => r.Id)];

    /// <summary>
    /// Content rules for scripts (design D16, call-safety spec): no instruction to open, touch, test, reset or repair;
    /// no reassurance; no diagnosis; and the caller is always told to call 911.
    /// </summary>
    public static IReadOnlyList<string> ScriptProblems(string? script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return ["The script is empty."];
        }

        var problems = new List<string>();
        if (ContentRules.FindUnsafeInstructions(script) is { Count: > 0 } instructions)
        {
            problems.Add($"Content rule violation: must not tell the caller to open, touch, test, reset or repair anything (found: {string.Join(", ", instructions)}).");
        }

        if (ContentRules.FindReassurance(script) is { Count: > 0 } reassurance)
        {
            problems.Add($"Content rule violation: must not reassure or imply the situation is safe (found: {string.Join(", ", reassurance)}).");
        }

        if (ContentRules.FindDiagnosis(script) is { Count: > 0 } diagnosis)
        {
            problems.Add($"Content rule violation: must not diagnose or assess the danger (found: {string.Join(", ", diagnosis)}).");
        }

        if (!script.Contains("911", StringComparison.Ordinal))
        {
            problems.Add("The script must tell the caller to call 911.");
        }

        return problems;
    }

    private static void ValidateRule(
        SafetyRule rule,
        IReadOnlyDictionary<string, string> scripts,
        IReadOnlyDictionary<string, bool> safetyQuestions,
        Action<string> add)
    {
        if (!IdPattern().IsMatch(rule.Id ?? ""))
        {
            add("The id must be lowercase letters, digits or '_', starting with a letter.");
        }

        if (!scripts.ContainsKey(rule.ScriptId ?? ""))
        {
            add($"Script '{rule.ScriptId}' does not exist.");
        }

        var triggers = rule.Triggers;
        if (triggers.Phrases.Count == 0 && triggers.CooccurringPhrases.Count == 0 && triggers.Answers is null)
        {
            add("The rule has no triggers.");
        }

        var phrases = triggers.Phrases.Concat(triggers.CooccurringPhrases.SelectMany(c => c.Groups).SelectMany(g => g));
        foreach (var phrase in phrases.Where(p => p is null || !PhrasePattern().IsMatch(p)))
        {
            add($"Phrase '{phrase}' must be plain lowercase words separated by single spaces, hyphens or apostrophes.");
        }

        foreach (var combination in triggers.CooccurringPhrases.Where(c => c.Groups.Count < 2 || c.Groups.Any(g => g.Count == 0)))
        {
            add("A co-occurring combination needs at least two non-empty groups.");
        }

        if (triggers.Answers is null)
        {
            return;
        }

        foreach (var questionId in TradeDefinitionValidator.Leaves(triggers.Answers).Select(l => l.QuestionId).Distinct())
        {
            if (!safetyQuestions.TryGetValue(questionId, out var safetyRelevant))
            {
                add($"The answer trigger references question '{questionId}', which no trade defines.");
            }
            else if (!safetyRelevant)
            {
                add($"The answer trigger references question '{questionId}', which is not marked safetyRelevant in every trade that defines it.");
            }
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex IdPattern();

    // Plain words only: phrases are data, never regular expressions, so a rule file cannot run anything or be slow.
    [GeneratedRegex("^[a-z0-9]+(?:[ '-][a-z0-9]+)*$")]
    private static partial Regex PhrasePattern();
}
