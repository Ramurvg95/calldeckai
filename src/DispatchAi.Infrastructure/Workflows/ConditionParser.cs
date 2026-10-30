using System.Text.Json;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Infrastructure.Workflows;

/// <summary>
/// Reads the condition language from JSON: <c>{"all": [...]}</c>, <c>{"any": [...]}</c>, <c>{"not": {...}}</c>, or a
/// question test <c>{"q": "id", "eq": value}</c> (also <c>in</c>, <c>answered: true</c>, <c>uncertain: true</c>).
/// Each object has exactly one operator. Values are booleans or strings.
/// </summary>
internal static class ConditionParser
{
    private static readonly string[] Composite = ["all", "any", "not"];
    private static readonly string[] Leaf = ["eq", "in", "answered", "uncertain"];

    /// <returns>The condition, or null with the problems added to <paramref name="errors"/>.</returns>
    public static Condition? Parse(JsonElement element, string path, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: a condition must be an object.");
            return null;
        }

        var names = element.EnumerateObject().Select(p => p.Name).ToList();
        var operators = names.Where(n => Composite.Contains(n) || Leaf.Contains(n)).ToList();
        var unknown = names.Where(n => n != "q" && !operators.Contains(n)).ToList();

        if (unknown.Count > 0)
        {
            errors.Add($"{path}: unknown condition key(s) {string.Join(", ", unknown.Select(n => $"'{n}'"))}.");
            return null;
        }

        if (operators.Count != 1)
        {
            errors.Add($"{path}: a condition needs exactly one of all, any, not, eq, in, answered, uncertain (found {operators.Count}).");
            return null;
        }

        var op = operators[0];
        var operand = element.GetProperty(op);

        if (Composite.Contains(op))
        {
            if (names.Contains("q"))
            {
                errors.Add($"{path}: '{op}' does not take 'q'.");
                return null;
            }

            return op == "not" ? ParseNot(operand, $"{path}.not", errors) : ParseList(op, operand, $"{path}.{op}", errors);
        }

        if (!element.TryGetProperty("q", out var q) || q.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(q.GetString()))
        {
            errors.Add($"{path}: '{op}' needs 'q' with the question id.");
            return null;
        }

        var questionId = q.GetString()!;
        switch (op)
        {
            case "eq":
                return ParseValue(operand, $"{path}.eq", errors) is { } value ? new EqCondition(questionId, value) : null;

            case "in":
                if (operand.ValueKind != JsonValueKind.Array || operand.GetArrayLength() == 0)
                {
                    errors.Add($"{path}.in: must be a non-empty array.");
                    return null;
                }

                var values = operand.EnumerateArray().Select((v, i) => ParseValue(v, $"{path}.in[{i}]", errors)).ToList();
                return values.All(v => v is not null) ? new InCondition(questionId, values!) : null;

            default:
                if (operand.ValueKind != JsonValueKind.True)
                {
                    errors.Add($"{path}.{op}: must be true.");
                    return null;
                }

                return op == "answered" ? new AnsweredCondition(questionId) : new UncertainCondition(questionId);
        }
    }

    private static Condition? ParseNot(JsonElement operand, string path, List<string> errors) =>
        Parse(operand, path, errors) is { } inner ? new NotCondition(inner) : null;

    private static Condition? ParseList(string op, JsonElement operand, string path, List<string> errors)
    {
        if (operand.ValueKind != JsonValueKind.Array || operand.GetArrayLength() == 0)
        {
            errors.Add($"{path}: must be a non-empty array of conditions.");
            return null;
        }

        var children = operand.EnumerateArray().Select((c, i) => Parse(c, $"{path}[{i}]", errors)).ToList();
        if (children.Any(c => c is null))
        {
            return null;
        }

        return op == "all" ? new AllCondition(children!) : new AnyCondition(children!);
    }

    private static AnswerValue? ParseValue(JsonElement value, string path, List<string> errors)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.True:
                return AnswerValue.Of(true);
            case JsonValueKind.False:
                return AnswerValue.Of(false);
            case JsonValueKind.String:
                return AnswerValue.Of(value.GetString()!);
            default:
                errors.Add($"{path}: a value must be true, false or a string.");
                return null;
        }
    }
}
