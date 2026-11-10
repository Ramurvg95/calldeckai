using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Intake;

/// <summary>
/// The deterministic, pure intake engine (design D15). For one category of a tenant's effective definition it merges
/// the submitted answers, detects contradictions, and picks exactly one next question: the first applicable,
/// unanswered question in definition order.
/// </summary>
/// <remarks>
/// Safety screening and trade/category classification run before question selection; urgency and the next action are
/// decided when intake completes.
/// </remarks>
public static class IntakeEngine
{
    public const int MaxPending = 6;
    public const int MaxTextAnswerLength = 500;

    /// <summary>The fixed question asked when the caller's problem is not yet matched to one offered category.</summary>
    public const string DescribeProblemQuestion = "Could you describe the problem you're having, so I can find the right service for you?";

    /// <summary>
    /// One intake turn for a call. Safety screening comes first and wins over everything else (call-safety spec);
    /// then the problem is classified if the session has no category yet (limited to what the tenant offers); then
    /// the next question is chosen.
    /// </summary>
    /// <param name="offerings">
    /// The tenant's effective definitions, at the version the session started with once it has one.
    /// </param>
    /// <param name="safetyRules">The platform safety rules. Required: no turn is processed without screening.</param>
    public static (IntakeState State, IntakeResult Result) Apply(
        IntakeOfferings offerings, SafetyRuleSet safetyRules, IntakeState state, IntakeUpdate update)
    {
        ArgumentNullException.ThrowIfNull(offerings);
        ArgumentNullException.ThrowIfNull(safetyRules);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(update);

        if (state.EscalatedRuleId is { } escalated)
        {
            // Escalation is final for the call: repeat it, ask nothing, record nothing.
            return (state, Escalation(safetyRules, safetyRules.Rules.Single(r => r.Id == escalated)));
        }

        // Process the turn normally first, so answers volunteered before an escalation are kept for the flagged lead.
        // Screening must not depend on that succeeding, so a failure is only re-thrown if nothing escalates.
        IntakeState next;
        IntakeResult result;
        try
        {
            (next, result) = ProcessTurn(offerings, state, update);
        }
        catch (InvalidOperationException) when (Screen(safetyRules, state, update) is not null)
        {
            (next, result) = (state, new IdentifyProblemResult(DescribeProblemQuestion, []));
        }

        if (Screen(safetyRules, next, update) is { } match)
        {
            return (next with { EscalatedRuleId = match.Rule.Id, PendingClarifications = new HashSet<string>() },
                Escalation(safetyRules, match.Rule));
        }

        return (next, result);
    }

    private static SafetyMatch? Screen(SafetyRuleSet safetyRules, IntakeState state, IntakeUpdate update)
    {
        // Screen the statement and every answer known for the call, including submitted answers the intake could
        // not record (for example, before the category is identified, or contradicting an earlier answer).
        var screened = new Dictionary<string, Answer>(state.Answers, StringComparer.Ordinal);
        foreach (var submitted in update.Answers ?? [])
        {
            if (submitted.QuestionId is { } id && AsAnswer(submitted) is { } answer)
            {
                screened[id] = answer;
            }
        }

        return SafetyScreen.Screen(safetyRules, update.Statement, screened);
    }

    private static (IntakeState State, IntakeResult Result) ProcessTurn(IntakeOfferings offerings, IntakeState state, IntakeUpdate update)
    {
        if (state.CategoryId is not null)
        {
            return Apply(SessionCategory(offerings, state), state, update);
        }

        switch (CategoryClassifier.Classify(offerings, update.Statement, update.TradeHint, update.CategoryHint))
        {
            case ClassifiedCategory classified:
                var started = state with
                {
                    Trade = classified.Definition.Trade,
                    DefinitionVersion = classified.Definition.Version,
                    CategoryId = classified.Category.Id,
                };

                // Answers volunteered in the same turn are applied to the category just identified.
                return Apply(classified.Category, started, update);

            case NotOfferedCategory notOffered:
                return (state, new NotOfferedResult(notOffered.Trade, notOffered.CategoryId, notOffered.Label) { Rejected = Unidentified(update) });

            case UnidentifiedCategory unidentified:
                return (state, new IdentifyProblemResult(DescribeProblemQuestion, unidentified.Candidates) { Rejected = Unidentified(update) });

            default:
                throw new InvalidOperationException("Unknown classification.");
        }
    }

    private static SafetyEscalationResult Escalation(SafetyRuleSet rules, SafetyRule rule) =>
        new(rule.Id, rule.Level, rules.Scripts[rule.ScriptId]);

    // Submitted values as given, without the intake's type checks: screening errs towards escalating.
    private static Answer? AsAnswer(SubmittedAnswer submitted) => submitted switch
    {
        { Value: { } value, Uncertain: true } => Answer.Uncertain(value),
        { Value: { } value } => Answer.Certain(value),
        { Uncertain: true } => Answer.Uncertain(),
        _ => null,
    };

    /// <summary>One intake turn for a session whose category is already known.</summary>
    public static (IntakeState State, IntakeResult Result) Apply(CategoryDefinition category, IntakeState state, IntakeUpdate update)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(update);

        // Options the caller named in their own words count as answered (call-flow-fixes F4); submitted answers win.
        if (StatedAnswers.Infer(category, state.Answers, update) is { Count: > 0 } stated)
        {
            update = update with { Answers = [.. update.Answers ?? [], .. stated] };
        }

        var questions = category.Questions.ToDictionary(q => q.Id, StringComparer.Ordinal);
        var answers = new Dictionary<string, Answer>(state.Answers, StringComparer.Ordinal);
        var clarifications = new HashSet<string>(state.PendingClarifications, StringComparer.Ordinal);
        var rejected = new List<RejectedAnswer>();
        var conflicts = new List<ClarifyResult>();

        foreach (var submitted in update.Answers ?? [])
        {
            if (!questions.TryGetValue(submitted.QuestionId ?? "", out var question))
            {
                rejected.Add(new(submitted.QuestionId ?? "", "Not a question in this intake."));
                continue;
            }

            if (ToAnswer(question, submitted) is not { } answer)
            {
                rejected.Add(new(question.Id, InvalidValueReason(question)));
                continue;
            }

            if (clarifications.Remove(question.Id) || !answers.TryGetValue(question.Id, out var recorded))
            {
                // A first answer, or the caller's clarification: record it as given.
                answers[question.Id] = answer;
            }
            else if (Merge(recorded, answer) is { } merged)
            {
                answers[question.Id] = merged;
            }
            else
            {
                conflicts.Add(new ClarifyResult(question, recorded.Value!, answer.Value!));
            }
        }

        // Answers that did not conflict are kept; the first conflict in definition order is asked about.
        if (conflicts.OrderBy(c => category.Questions.ToList().IndexOf(c.Question)).FirstOrDefault() is { } conflict)
        {
            clarifications.Add(conflict.Question.Id);
            return (state with { Answers = answers, PendingClarifications = clarifications }, conflict with { Rejected = rejected });
        }

        var newState = state with { Answers = answers, PendingClarifications = clarifications };
        return (newState, NextStep(category, answers) with { Rejected = rejected });
    }

    private static CategoryDefinition SessionCategory(IntakeOfferings offerings, IntakeState state)
    {
        var definition = offerings.Offered.FirstOrDefault(d => d.Trade == state.Trade)
            ?? throw new InvalidOperationException($"The session's trade '{state.Trade}' is not in the offerings.");

        if (definition.Version != state.DefinitionVersion)
        {
            throw new InvalidOperationException(
                $"The session started with {state.Trade} v{state.DefinitionVersion}; pass that version's effective definition, not v{definition.Version}.");
        }

        return definition.Categories.FirstOrDefault(c => c.Id == state.CategoryId)
            ?? throw new InvalidOperationException($"The session's category '{state.CategoryId}' is not in the {state.Trade} offering.");
    }

    // Answers cannot be checked before the category is known, so none are recorded on these turns.
    private static RejectedAnswer[] Unidentified(IntakeUpdate update) =>
        [.. (update.Answers ?? []).Select(a => new RejectedAnswer(a.QuestionId ?? "", "The problem is not identified yet; submit this answer again once it is."))];

    /// <summary>Questions whose condition holds for the given answers and that have no recorded answer, in order.</summary>
    public static IEnumerable<QuestionDefinition> UnansweredApplicable(CategoryDefinition category, IReadOnlyDictionary<string, Answer> answers) =>
        category.Questions.Where(q => !answers.ContainsKey(q.Id) && (q.When is null || ConditionEvaluator.Evaluate(q.When, answers)));

    private static IntakeResult NextStep(CategoryDefinition category, IReadOnlyDictionary<string, Answer> answers)
    {
        var remaining = UnansweredApplicable(category, answers).ToList();

        // Complete once every applicable required question is answered. Optional questions are only asked while
        // required ones remain, and unanswered optional ones are listed in the summary (task 4.6).
        if (!remaining.Any(q => q.Required))
        {
            // The category is the tenant's effective one, so its booking policy already includes any override.
            return new CompleteResult(category.BookingPolicy, UrgencyClassifier.Classify(category, answers));
        }

        return new AskResult(remaining[0], [.. remaining.Skip(1).Take(MaxPending)]);
    }

    /// <summary>
    /// Combines a new answer with the recorded one, or returns null for a contradiction (two different certain values).
    /// </summary>
    private static Answer? Merge(Answer recorded, Answer submitted)
    {
        if (submitted.IsUncertain)
        {
            // "Not sure" never overrides a definite answer; a newer uncertain guess replaces an older one.
            return recorded.IsUncertain ? submitted : recorded;
        }

        if (recorded.IsUncertain || Equals(recorded.Value, submitted.Value))
        {
            // A definite answer resolves earlier uncertainty; repeating the same value changes nothing.
            return submitted;
        }

        return null;
    }

    private static Answer? ToAnswer(QuestionDefinition question, SubmittedAnswer submitted)
    {
        if (submitted.Value is null)
        {
            return submitted.Uncertain ? Answer.Uncertain() : null;
        }

        var value = Normalize(question, submitted.Value);
        if (value is null)
        {
            return null;
        }

        return submitted.Uncertain ? Answer.Uncertain(value) : Answer.Certain(value);
    }

    private static AnswerValue? Normalize(QuestionDefinition question, AnswerValue value) => (question.Type, value) switch
    {
        (AnswerType.Boolean, BooleanValue) => value,
        (AnswerType.Choice, TextValue text) when question.Options.Contains(text.Value) => value,
        (AnswerType.Text, TextValue text) when text.Value.Trim() is { Length: > 0 and <= MaxTextAnswerLength } trimmed =>
            AnswerValue.Of(trimmed),
        _ => null,
    };

    private static string InvalidValueReason(QuestionDefinition question) => question.Type switch
    {
        AnswerType.Boolean => "Expected true or false.",
        AnswerType.Choice => $"Expected one of: {string.Join(", ", question.Options)}.",
        _ => $"Expected non-empty text of at most {MaxTextAnswerLength} characters.",
    };
}
