using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Intake;

/// <summary>
/// Classifies urgency from a category's ordered rules (trade-intake spec): the first rule whose condition holds wins,
/// otherwise the category's default. Deterministic; urgency never comes from tool arguments.
/// </summary>
public static class UrgencyClassifier
{
    public static UrgencyLevel Classify(CategoryDefinition category, IReadOnlyDictionary<string, Answer> answers)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(answers);

        return category.UrgencyRules.FirstOrDefault(rule => ConditionEvaluator.Evaluate(rule.When, answers)) is { } match
            ? match.Level
            : category.DefaultUrgency;
    }
}
