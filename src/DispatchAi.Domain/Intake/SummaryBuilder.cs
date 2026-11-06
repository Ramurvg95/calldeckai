using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Intake;

/// <summary>
/// The structured service summary for the technician (trade-intake spec). Everything in it is what the caller
/// reported; there is deliberately no field for a diagnosis or a cause.
/// </summary>
/// <param name="Urgency">
/// From the category's urgency rules; always urgent for a call escalated for safety; otherwise null while the problem is
/// not identified.
/// </param>
/// <param name="SafetyFlags">For example <c>life_safety</c> when the call was escalated.</param>
/// <param name="EscalatedRuleId">The safety rule that escalated the call, if any.</param>
/// <param name="Answers">Every recorded answer: summary fields first, in definition order, then the rest.</param>
/// <param name="UnansweredOptional">Optional questions that applied but were not answered.</param>
/// <param name="TechnicianSummary">One short paragraph built from the fields above; always starts "Customer reports".</param>
public sealed record ServiceSummary(
    string? Trade,
    string? CategoryId,
    string? CategoryLabel,
    UrgencyLevel? Urgency,
    IReadOnlyList<string> SafetyFlags,
    string? EscalatedRuleId,
    IReadOnlyList<ReportedAnswer> Answers,
    IReadOnlyList<string> UnansweredOptional,
    string TechnicianSummary);

/// <param name="Label">The question id in words, for example "leak location".</param>
/// <param name="Value">The answer in words ("yes", "under sink", the caller's text), or null if the caller was unsure.</param>
public sealed record ReportedAnswer(string QuestionId, string Label, string? Value, bool Uncertain);

public static class SummaryBuilder
{
    public const string LifeSafetyFlag = "life_safety";

    /// <param name="definition">
    /// The tenant's effective definition for the session's trade and version; null if the problem was never identified.
    /// </param>
    public static ServiceSummary Build(IntakeState state, TradeDefinition? definition)
    {
        ArgumentNullException.ThrowIfNull(state);

        IReadOnlyList<string> flags = state.IsEscalated ? [LifeSafetyFlag] : [];
        var category = definition?.Categories.FirstOrDefault(c => c.Id == state.CategoryId);

        if (category is null)
        {
            var unidentified = state.IsEscalated
                ? $"Customer reports a problem that was not identified before the call was escalated for safety ({Words(state.EscalatedRuleId!)})."
                : "Customer reports a problem that was not identified during the call.";
            // An escalated call is urgent even when the problem was never identified (as its life-safety lead is).
            return new ServiceSummary(state.Trade, state.CategoryId, null, state.IsEscalated ? UrgencyLevel.Urgent : null, flags, state.EscalatedRuleId, [], [], unidentified);
        }

        var order = category.SummaryFields
            .Concat(category.Questions.Select(q => q.Id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var answers = order
            .Where(state.Answers.ContainsKey)
            .Select(id => Report(id, category.Questions.FirstOrDefault(q => q.Id == id), state.Answers[id]))
            .ToList();
        var unansweredOptional = IntakeEngine.UnansweredApplicable(category, state.Answers)
            .Where(q => !q.Required)
            .Select(q => q.Id)
            .ToList();
        var urgency = state.IsEscalated ? UrgencyLevel.Urgent : UrgencyClassifier.Classify(category, state.Answers);

        return new ServiceSummary(
            definition!.Trade,
            category.Id,
            category.Label,
            urgency,
            flags,
            state.EscalatedRuleId,
            answers,
            unansweredOptional,
            TechnicianText(definition.Trade, category, urgency, state.EscalatedRuleId, answers, unansweredOptional));
    }

    private static string TechnicianText(
        string trade,
        CategoryDefinition category,
        UrgencyLevel urgency,
        string? escalatedRuleId,
        IReadOnlyList<ReportedAnswer> answers,
        IReadOnlyList<string> unansweredOptional)
    {
        var parts = new List<string>();

        var reported = answers.Where(a => a.Value is not null).Select(a => $"{a.Label}: {a.Value}{(a.Uncertain ? " (not sure)" : "")}").ToList();
        parts.Add(reported.Count > 0
            ? $"Customer reports {category.Label.ToLowerInvariant()} ({trade}); {string.Join("; ", reported)}."
            : $"Customer reports {category.Label.ToLowerInvariant()} ({trade}).");

        if (answers.Where(a => a.Uncertain).Select(a => a.Label).ToList() is { Count: > 0 } uncertain)
        {
            parts.Add($"Uncertain: {string.Join(", ", uncertain)}.");
        }

        if (unansweredOptional.Count > 0)
        {
            parts.Add($"Not answered: {string.Join(", ", unansweredOptional.Select(Words))}.");
        }

        parts.Add($"Urgency: {urgency.ToString().ToLowerInvariant()}.");

        if (escalatedRuleId is not null)
        {
            parts.Add($"SAFETY ESCALATION: {Words(escalatedRuleId)}; the caller was given the safety script and the call ended.");
        }

        return string.Join(" ", parts);
    }

    private static ReportedAnswer Report(string id, QuestionDefinition? question, Answer answer) =>
        new(id, Words(id), answer.Value is null ? null : Display(question, answer.Value), answer.IsUncertain);

    private static string Display(QuestionDefinition? question, AnswerValue value) => value switch
    {
        BooleanValue b => b.Value ? "yes" : "no",
        TextValue t when question?.Type == AnswerType.Choice => Words(t.Value),
        TextValue t => t.Value,
        _ => value.ToString() ?? "",
    };

    // Ids are lowercase with underscores: "leak_location" -> "leak location".
    private static string Words(string id) => id.Replace('_', ' ');
}
