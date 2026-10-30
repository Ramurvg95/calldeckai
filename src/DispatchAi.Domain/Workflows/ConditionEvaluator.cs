namespace DispatchAi.Domain.Workflows;

/// <summary>
/// Evaluates a <see cref="Condition"/> against the answers recorded so far. Pure and deterministic.
/// </summary>
/// <remarks>
/// A question with no recorded answer makes every leaf about it false (so <c>not eq</c> is true). Unknown question
/// ids are therefore indistinguishable from unanswered ones here; the definition validator rejects them at load time.
/// </remarks>
public static class ConditionEvaluator
{
    public static bool Evaluate(Condition condition, IReadOnlyDictionary<string, Answer> answers)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(answers);

        return condition switch
        {
            AllCondition all => all.Conditions.All(c => Evaluate(c, answers)),
            AnyCondition any => any.Conditions.Any(c => Evaluate(c, answers)),
            NotCondition not => !Evaluate(not.Condition, answers),
            EqCondition eq => ValueOf(eq.QuestionId, answers) is { } value && value.Equals(eq.Value),
            InCondition @in => ValueOf(@in.QuestionId, answers) is { } value && @in.Values.Contains(value),
            AnsweredCondition answered => answers.ContainsKey(answered.QuestionId),
            UncertainCondition uncertain => answers.TryGetValue(uncertain.QuestionId, out var answer) && answer.IsUncertain,
            _ => throw new NotSupportedException($"Unknown condition type {condition.GetType().Name}."),
        };
    }

    private static AnswerValue? ValueOf(string questionId, IReadOnlyDictionary<string, Answer> answers) =>
        answers.TryGetValue(questionId, out var answer) ? answer.Value : null;
}
