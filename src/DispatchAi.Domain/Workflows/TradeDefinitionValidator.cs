using System.Text.RegularExpressions;

namespace DispatchAi.Domain.Workflows;

/// <summary>
/// Semantic checks on a parsed definition (structure is checked by the loader). Pure, so the same checks also run on
/// a tenant's effective definition.
/// </summary>
public static partial class TradeDefinitionValidator
{
    /// <summary>Contact fields a category's <c>leadRequires</c> may name, besides its own question ids.</summary>
    public static readonly IReadOnlySet<string> ContactFields = new HashSet<string>(StringComparer.Ordinal) { "name", "phone", "address" };

    public const int QuestionTextMaxLength = 300;

    // Above this many answer combinations the reachability check is skipped rather than slowing startup.
    private const long MaxCombinations = 50_000;

    public static IReadOnlyList<DefinitionError> Validate(TradeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var errors = new List<DefinitionError>();
        void Add(string? category, string? question, string message) =>
            errors.Add(new("", definition.Trade, category, question, message));

        if (definition.Trade is null || !TradeIdPattern().IsMatch(definition.Trade))
        {
            Add(null, null, "The trade id must be lowercase letters, digits or '-', starting with a letter.");
        }

        if (definition.Version < 1)
        {
            Add(null, null, "The version must be 1 or greater.");
        }

        if (definition.Categories.Count == 0)
        {
            Add(null, null, "The definition has no categories.");
        }

        foreach (var duplicate in Duplicates(definition.Categories.Select(c => c.Id)))
        {
            Add(duplicate, null, "The category id is used more than once.");
        }

        foreach (var category in definition.Categories)
        {
            ValidateCategory(category, (question, message) => Add(category.Id, question, message));
        }

        return errors;
    }

    private static void ValidateCategory(CategoryDefinition category, Action<string?, string> add)
    {
        if (!IdPattern().IsMatch(category.Id ?? ""))
        {
            add(null, "The category id must be lowercase letters, digits or '_', starting with a letter.");
        }

        if (string.IsNullOrWhiteSpace(category.Label))
        {
            add(null, "The category has no label.");
        }

        AddContentViolations(category.Label, message => add(null, message));

        if (category.ClassifierHints.Count == 0 || category.ClassifierHints.Any(string.IsNullOrWhiteSpace))
        {
            add(null, "The category needs at least one non-empty classifier hint.");
        }

        if (category.Questions.Count == 0)
        {
            add(null, "The category has no questions.");
        }

        foreach (var duplicate in Duplicates(category.Questions.Select(q => q.Id)))
        {
            add(duplicate, "The question id is used more than once in this category.");
        }

        var questions = category.Questions
            .Where(q => q.Id is not null)
            .GroupBy(q => q.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var question in category.Questions)
        {
            ValidateQuestion(question, questions, message => add(question.Id, message));
        }

        foreach (var cycle in FindConditionCycles(category.Questions, questions))
        {
            add(cycle[0], $"Its condition is part of a cycle: {string.Join(" → ", cycle)}.");
        }

        for (var i = 0; i < category.UrgencyRules.Count; i++)
        {
            var problems = ConditionProblems(category.UrgencyRules[i].When, questions);
            foreach (var problem in problems)
            {
                add(null, $"Urgency rule {i + 1}: {problem}");
            }
        }

        foreach (var field in category.LeadRequires.Where(f => !ContactFields.Contains(f) && !questions.ContainsKey(f)))
        {
            add(null, $"leadRequires names '{field}', which is neither a contact field ({string.Join(", ", ContactFields)}) nor a question.");
        }

        foreach (var field in category.SummaryFields.Where(f => !questions.ContainsKey(f)))
        {
            add(null, $"summaryFields names unknown question '{field}'.");
        }

        foreach (var duplicate in Duplicates(category.SummaryFields))
        {
            add(null, $"summaryFields lists '{duplicate}' more than once.");
        }
    }

    private static void ValidateQuestion(
        QuestionDefinition question, IReadOnlyDictionary<string, QuestionDefinition> questions, Action<string> add)
    {
        if (!IdPattern().IsMatch(question.Id ?? ""))
        {
            add("The question id must be lowercase letters, digits or '_', starting with a letter.");
        }

        if (string.IsNullOrWhiteSpace(question.Text))
        {
            add("The question has no text.");
        }
        else if (question.Text.Length > QuestionTextMaxLength)
        {
            add($"The question text must be at most {QuestionTextMaxLength} characters.");
        }

        AddContentViolations(question.Text, add);

        if (question.Type == AnswerType.Choice)
        {
            if (question.Options.Count < 2)
            {
                add("A choice question needs at least two options.");
            }

            foreach (var duplicate in Duplicates(question.Options))
            {
                add($"Option '{duplicate}' is listed more than once.");
            }
        }
        else if (question.Options.Count > 0)
        {
            add($"Only choice questions have options; this one is {question.Type}.");
        }

        if (question.When is null)
        {
            return;
        }

        var problems = ConditionProblems(question.When, questions);
        if (Leaves(question.When).Any(l => l.QuestionId == question.Id))
        {
            problems.Add("Its condition depends on its own answer.");
        }

        foreach (var problem in problems)
        {
            add(problem);
        }

        if (problems.Count == 0 && question.Required && !IsSatisfiable(question.When, questions))
        {
            add("This required question can never be asked: no combination of answers satisfies its condition.");
        }
    }

    /// <summary>Unknown question references and values that cannot match the referenced question.</summary>
    private static List<string> ConditionProblems(Condition condition, IReadOnlyDictionary<string, QuestionDefinition> questions)
    {
        var problems = new List<string>();
        foreach (var leaf in Leaves(condition))
        {
            if (!questions.TryGetValue(leaf.QuestionId, out var referenced))
            {
                problems.Add($"The condition references unknown question '{leaf.QuestionId}'.");
                continue;
            }

            var values = leaf switch
            {
                EqCondition eq => [eq.Value],
                InCondition @in => @in.Values,
                _ => [],
            };

            foreach (var value in values)
            {
                if (ValueProblem(referenced, value) is { } problem)
                {
                    problems.Add(problem);
                }
            }
        }

        return problems;
    }

    private static string? ValueProblem(QuestionDefinition question, AnswerValue value) => (question.Type, value) switch
    {
        (AnswerType.Boolean, BooleanValue) => null,
        (AnswerType.Choice, TextValue text) when question.Options.Contains(text.Value) => null,
        (AnswerType.Choice, TextValue text) =>
            $"The condition compares '{question.Id}' with '{text.Value}', which is not one of its options.",
        (AnswerType.Text, TextValue) => null,
        _ => $"The condition compares {question.Type.ToString().ToLowerInvariant()} question '{question.Id}' with a {Describe(value)}.",
    };

    private static string Describe(AnswerValue value) => value is BooleanValue ? "true/false value" : "text value";

    /// <summary>
    /// True if some combination of answers to the referenced questions makes the condition hold. Each referenced
    /// question can be unanswered, uncertain, or answered with any value (for text questions: each literal the
    /// condition mentions, plus one other value), certain or uncertain.
    /// </summary>
    private static bool IsSatisfiable(Condition condition, IReadOnlyDictionary<string, QuestionDefinition> questions)
    {
        var leaves = Leaves(condition).ToList();
        var ids = leaves.Select(l => l.QuestionId).Distinct(StringComparer.Ordinal).ToList();
        var domains = ids.Select(id => PossibleAnswers(questions[id], leaves.Where(l => l.QuestionId == id))).ToList();

        if (domains.Aggregate(1L, (product, domain) => product * domain.Count) > MaxCombinations)
        {
            return true;
        }

        var position = new int[ids.Count];
        while (true)
        {
            var answers = new Dictionary<string, Answer>(StringComparer.Ordinal);
            for (var i = 0; i < ids.Count; i++)
            {
                if (domains[i][position[i]] is { } answer)
                {
                    answers[ids[i]] = answer;
                }
            }

            if (ConditionEvaluator.Evaluate(condition, answers))
            {
                return true;
            }

            // Advance like an odometer; when every position wraps, all combinations have been tried.
            var digit = 0;
            while (digit < ids.Count && ++position[digit] == domains[digit].Count)
            {
                position[digit++] = 0;
            }

            if (digit == ids.Count)
            {
                return false;
            }
        }
    }

    private static List<Answer?> PossibleAnswers(QuestionDefinition question, IEnumerable<QuestionCondition> leaves)
    {
        IEnumerable<AnswerValue> values = question.Type switch
        {
            AnswerType.Boolean => [AnswerValue.Of(true), AnswerValue.Of(false)],
            AnswerType.Choice => question.Options.Select(AnswerValue.Of),
            _ => leaves
                .SelectMany(l => l switch { EqCondition eq => [eq.Value], InCondition @in => @in.Values, _ => [] })
                .Append(AnswerValue.Of("\u0001any other text"))
                .Distinct(),
        };

        List<Answer?> answers = [null, Answer.Uncertain()];
        foreach (var value in values)
        {
            answers.Add(Answer.Certain(value));
            answers.Add(Answer.Uncertain(value));
        }

        return answers;
    }

    private static IEnumerable<List<string>> FindConditionCycles(
        IReadOnlyList<QuestionDefinition> ordered, IReadOnlyDictionary<string, QuestionDefinition> questions)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1 = on the current path, 2 = done
        var path = new List<string>();
        var cycles = new List<List<string>>();

        void Visit(string id)
        {
            state[id] = 1;
            path.Add(id);
            var dependencies = questions[id].When is { } when
                ? Leaves(when).Select(l => l.QuestionId).Where(d => d != id && questions.ContainsKey(d)).Distinct()
                : [];

            foreach (var dependency in dependencies)
            {
                if (state.GetValueOrDefault(dependency) == 1)
                {
                    cycles.Add([.. path.Skip(path.IndexOf(dependency)), dependency]);
                }
                else if (state.GetValueOrDefault(dependency) == 0)
                {
                    Visit(dependency);
                }
            }

            path.RemoveAt(path.Count - 1);
            state[id] = 2;
        }

        foreach (var question in ordered.Where(q => q.Id is not null && questions.ContainsKey(q.Id)))
        {
            if (state.GetValueOrDefault(question.Id) == 0)
            {
                Visit(question.Id);
            }
        }

        return cycles;
    }

    private static void AddContentViolations(string? text, Action<string> add)
    {
        var words = ContentRules.FindUnsafeInstructions(text);
        if (words.Count > 0)
        {
            add($"Content rule violation: the text must not tell the caller to open, touch, test, reset or repair anything (found: {string.Join(", ", words)}).");
        }
    }

    internal static IEnumerable<QuestionCondition> Leaves(Condition condition) => condition switch
    {
        AllCondition all => all.Conditions.SelectMany(Leaves),
        AnyCondition any => any.Conditions.SelectMany(Leaves),
        NotCondition not => Leaves(not.Condition),
        QuestionCondition leaf => [leaf],
        _ => [],
    };

    private static IEnumerable<string> Duplicates(IEnumerable<string?> ids) =>
        ids.Where(id => id is not null).GroupBy(id => id!, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key);

    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")]
    private static partial Regex TradeIdPattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex IdPattern();
}
