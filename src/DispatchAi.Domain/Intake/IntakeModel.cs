using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;

namespace DispatchAi.Domain.Intake;

/// <summary>
/// What is known about one call's intake so far. Immutable: the engine returns a new state for every update, which
/// the session store saves with optimistic concurrency (AP12).
/// </summary>
/// <param name="PendingClarifications">
/// Questions the engine asked the caller to clarify. The next answer to one of them replaces the recorded value
/// instead of being reported as another contradiction.
/// </param>
/// <param name="Trade">Set once the problem is classified; the session keeps this trade and version for the call.</param>
/// <param name="DefinitionVersion">The platform definition version the session started with.</param>
/// <param name="CategoryId">The classified category, or null while the problem is not yet identified.</param>
/// <param name="EscalatedRuleId">
/// The safety rule that escalated this call. Once set it never clears: every later update returns the same escalation.
/// </param>
public sealed record IntakeState(
    IReadOnlyDictionary<string, Answer> Answers,
    IReadOnlySet<string> PendingClarifications,
    string? Trade = null,
    int? DefinitionVersion = null,
    string? CategoryId = null,
    string? EscalatedRuleId = null)
{
    public static IntakeState Empty { get; } = new(new Dictionary<string, Answer>(), new HashSet<string>());

    /// <summary>Booking and availability must be refused for an escalated call (call-safety spec).</summary>
    public bool IsEscalated => EscalatedRuleId is not null;
}

/// <summary>An answer the assistant submits (tool arguments, so untrusted until validated).</summary>
/// <param name="Value">Null only for an uncertain answer with no best guess ("I'm not sure").</param>
public sealed record SubmittedAnswer(string QuestionId, AnswerValue? Value, bool Uncertain = false);

/// <param name="Statement">What the caller said this turn; used for classification and screened for safety (task 4.5).</param>
/// <param name="TradeHint">The assistant's guess at the trade. Untrusted: only narrows the search to a real trade.</param>
/// <param name="CategoryHint">The assistant's guess at the category. Untrusted: used only if it names a real category.</param>
public sealed record IntakeUpdate(
    string? Statement,
    IReadOnlyList<SubmittedAnswer> Answers,
    string? TradeHint = null,
    string? CategoryHint = null);

/// <summary>What the tenant offers, and what the platform knows, for classifying a caller's problem.</summary>
/// <param name="Offered">The tenant's effective definitions for its enabled trades (only enabled categories).</param>
/// <param name="Platform">Every platform trade's latest definition, so requests outside the offer are recognised.</param>
public sealed record IntakeOfferings(IReadOnlyList<TradeDefinition> Offered, IReadOnlyList<TradeDefinition> Platform);

/// <summary>A submitted answer that was not recorded, and why. The question stays unanswered.</summary>
public sealed record RejectedAnswer(string QuestionId, string Reason);

/// <summary>The engine's single decision for this turn.</summary>
public abstract record IntakeResult
{
    /// <summary>Submitted answers that could not be recorded; reported with every kind of result.</summary>
    public IReadOnlyList<RejectedAnswer> Rejected { get; init; } = [];
}

/// <summary>Ask exactly this question next.</summary>
/// <param name="Pending">
/// Other applicable questions still unanswered (at most <see cref="IntakeEngine.MaxPending"/>), so the assistant can
/// submit answers the caller has already volunteered instead of asking for them again.
/// </param>
public sealed record AskResult(QuestionDefinition Question, IReadOnlyList<QuestionDefinition> Pending) : IntakeResult;

/// <summary>A new answer contradicts the recorded one. Neither is chosen until the caller clarifies.</summary>
public sealed record ClarifyResult(QuestionDefinition Question, AnswerValue Recorded, AnswerValue Submitted) : IntakeResult;

/// <summary>Every applicable required question is answered.</summary>
/// <param name="Next">
/// The single next action, from the category's booking policy after the tenant's configuration is applied:
/// offer booking, capture a lead, or hand off for a callback.
/// </param>
/// <param name="Urgency">From the category's urgency rules over the recorded answers.</param>
public sealed record CompleteResult(BookingPolicy Next, UrgencyLevel Urgency) : IntakeResult;

/// <summary>
/// Life-safety escalation: read <see cref="Script"/> to the caller and end the call. Contains no intake question.
/// </summary>
public sealed record SafetyEscalationResult(string RuleId, SafetyLevel Level, string Script) : IntakeResult
{
    public bool EndCall => true;
}

/// <summary>The caller's problem is one the business does not offer. No intake questions for it are asked.</summary>
public sealed record NotOfferedResult(string Trade, string CategoryId, string CategoryLabel) : IntakeResult;

/// <summary>
/// The problem could not be matched to one offered category yet. Ask <see cref="QuestionText"/>; if
/// <see cref="Candidates"/> is not empty, the caller's problem may be one of those.
/// </summary>
public sealed record IdentifyProblemResult(string QuestionText, IReadOnlyList<CategoryCandidate> Candidates) : IntakeResult;

public sealed record CategoryCandidate(string Trade, string CategoryId, string Label);
