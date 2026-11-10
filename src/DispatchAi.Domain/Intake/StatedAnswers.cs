using System.Text.RegularExpressions;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Intake;

/// <summary>
/// Choice answers the caller already gave in their own words (call-flow-fixes design F4): "I have a leak in my kitchen
/// ceiling" answers "Where is the water coming from?" with <c>ceiling</c>. Found on real calls, where the assistant
/// asked the question anyway. Pure and deliberately strict.
/// </summary>
public static partial class StatedAnswers
{
    /// <summary>Small words skipped between an option's words: "under the sink" names <c>under_sink</c>.</summary>
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal) { "the", "my", "a", "an", "our", "of", "in", "on", "at" };

    /// <summary>
    /// Words that deny what follows ("no noise", "it's not the ceiling", "isn't"): an option within three words after
    /// one is not inferred. "isn't" is split into "isn" and "t" by the word pattern.
    /// </summary>
    private static readonly HashSet<string> Negations = new(StringComparer.Ordinal)
    {
        "no", "not", "never", "without", "none", "nothing", "isn", "aren", "wasn", "don", "doesn", "didn", "neither", "nor",
    };

    /// <summary>
    /// For each applicable, unanswered choice question that the assistant did not answer in this turn: the one option
    /// the statement names, if exactly one does and it is not <c>other</c>.
    /// </summary>
    public static IReadOnlyList<SubmittedAnswer> Infer(CategoryDefinition category, IReadOnlyDictionary<string, Answer> answers, IntakeUpdate update)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrWhiteSpace(update.Statement))
        {
            return [];
        }

        var words = Words(update.Statement);
        var skip = (update.Answers ?? []).Select(a => a.QuestionId).ToHashSet(StringComparer.Ordinal);
        var known = new Dictionary<string, Answer>(answers, StringComparer.Ordinal);
        var inferred = new List<SubmittedAnswer>();

        // Repeated until nothing new is found: an inferred answer can make a later question apply ("a rotten-egg odor"
        // answers "noise or odor?" and then "what kind of odor?").
        bool found;
        do
        {
            found = false;
            foreach (var question in IntakeEngine.UnansweredApplicable(category, known)
                .Where(q => q.Type == AnswerType.Choice && !skip.Contains(q.Id)).ToList())
            {
                skip.Add(question.Id); // each question is looked at once
                var named = question.Options.Where(option => option != "other" && Names(words, option)).ToList();
                if (named.Count == 1)
                {
                    var value = AnswerValue.Of(named[0]);
                    inferred.Add(new SubmittedAnswer(question.Id, value));
                    known[question.Id] = Answer.Certain(value);
                    found = true;
                }
            }
        }
        while (found);

        return inferred;
    }

    /// <summary>
    /// An option is named when, for one of its alternatives (<c>wall_or_floor</c> → wall | floor), its words appear next
    /// to each other in the statement, skipping small words, each allowing a plural.
    /// </summary>
    public static bool Names(IReadOnlyList<string> statementWords, string optionId)
    {
        ArgumentNullException.ThrowIfNull(statementWords);
        var alternatives = optionId.Split("_or_", StringSplitOptions.RemoveEmptyEntries).Select(a => a.Split('_', StringSplitOptions.RemoveEmptyEntries));
        return alternatives.Any(parts => Contains(statementWords, parts));
    }

    private static bool Contains(IReadOnlyList<string> words, IReadOnlyList<string> parts)
    {
        for (var start = 0; start < words.Count; start++)
        {
            var at = start;
            var matched = 0;
            while (matched < parts.Count && at < words.Count)
            {
                if (Same(words[at], parts[matched]))
                {
                    matched++;
                    at++;
                }
                else if (matched > 0 && Filler.Contains(words[at]))
                {
                    at++; // "under the sink"
                }
                else
                {
                    break;
                }
            }

            if (matched == parts.Count && !Denied(words, start))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Denied(IReadOnlyList<string> words, int start)
    {
        for (var i = Math.Max(0, start - 3); i < start; i++)
        {
            if (Negations.Contains(words[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Same(string word, string part) => word == part || word == part + "s" || word == part + "es";

    public static IReadOnlyList<string> Words(string statement) =>
        [.. Word().Matches(statement.ToLowerInvariant()).Select(m => m.Value)];

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex Word();
}
