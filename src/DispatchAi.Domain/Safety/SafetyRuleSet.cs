using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Safety;

/// <summary>
/// The platform-owned safety rules (<c>workflows/safety-rules.v{n}.json</c>, design D16). Tenants can never edit,
/// disable or reorder them.
/// </summary>
/// <param name="Scripts">Fixed caller-facing scripts by id; rules refer to them by <see cref="SafetyRule.ScriptId"/>.</param>
public sealed record SafetyRuleSet(int Version, IReadOnlyList<SafetyRule> Rules, IReadOnlyDictionary<string, string> Scripts)
{
    /// <summary>
    /// The danger words speech recognition is told to listen for (smoother-call-turns design S2): platform-owned and
    /// reviewed with the rules, never taken from tenant text.
    /// </summary>
    public IReadOnlyList<string> KeyTerms { get; init; } = [];
}

/// <param name="Review">Who reviewed the rule and its script, and when. Required outside Development.</param>
public sealed record SafetyRule(string Id, SafetyLevel Level, SafetyTriggers Triggers, string ScriptId, SafetyReview Review);

/// <summary>A rule fires when any of its triggers matches.</summary>
/// <param name="Phrases">Plain phrases matched case-insensitively on word boundaries in what the caller said.</param>
/// <param name="CooccurringPhrases">
/// Each combination fires when every one of its groups has a phrase in the same statement, for example a symptom
/// and a fuel-burning appliance (carbon monoxide).
/// </param>
/// <param name="Answers">A condition on recorded answers, in the same language as trade definitions.</param>
public sealed record SafetyTriggers(
    IReadOnlyList<string> Phrases,
    IReadOnlyList<PhraseCombination> CooccurringPhrases,
    Condition? Answers);

public sealed record PhraseCombination(IReadOnlyList<IReadOnlyList<string>> Groups);

public sealed record SafetyReview(string? ReviewedBy, DateOnly? ReviewedOn)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(ReviewedBy) && ReviewedOn is not null;
}

public enum SafetyLevel
{
    LifeSafety,
}
