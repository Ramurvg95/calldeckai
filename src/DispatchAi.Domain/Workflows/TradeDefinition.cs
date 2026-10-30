namespace DispatchAi.Domain.Workflows;

/// <summary>
/// A versioned, platform-owned intake workflow for one trade (design D15), loaded from
/// <c>workflows/trades/{trade}.v{n}.json</c>. Adding a trade means adding a definition, not engine code.
/// </summary>
public sealed record TradeDefinition(string Trade, int Version, IReadOnlyList<CategoryDefinition> Categories);

/// <summary>One problem category within a trade, such as plumbing <c>active_leak</c>.</summary>
/// <param name="ClassifierHints">Words and phrases that suggest this category when classifying the caller's statement.</param>
/// <param name="Questions">Asked in this order; the engine picks the first applicable, unanswered one.</param>
/// <param name="UrgencyRules">Evaluated in order; the first match wins, otherwise <paramref name="DefaultUrgency"/>.</param>
/// <param name="BookingPolicy">What happens once intake completes; tenants may override it per category.</param>
/// <param name="LeadRequires">Fields (contact fields or question ids) a lead must have for this category.</param>
/// <param name="SummaryFields">Question ids shown, in order, in the technician summary.</param>
public sealed record CategoryDefinition(
    string Id,
    string Label,
    IReadOnlyList<string> ClassifierHints,
    IReadOnlyList<QuestionDefinition> Questions,
    IReadOnlyList<UrgencyRule> UrgencyRules,
    UrgencyLevel DefaultUrgency,
    BookingPolicy BookingPolicy,
    IReadOnlyList<string> LeadRequires,
    IReadOnlyList<string> SummaryFields);

/// <param name="Options">Allowed option ids for <see cref="AnswerType.Choice"/>; empty for other types.</param>
/// <param name="SafetyRelevant">Feeds safety screening; tenants can never remove or change it.</param>
/// <param name="When">The question applies only when this holds; null means it always applies.</param>
public sealed record QuestionDefinition(
    string Id,
    string Text,
    AnswerType Type,
    IReadOnlyList<string> Options,
    bool Required,
    bool SafetyRelevant = false,
    Condition? When = null);

public sealed record UrgencyRule(Condition When, UrgencyLevel Level);

public enum AnswerType
{
    Boolean,
    Choice,
    Text,
}

public enum UrgencyLevel
{
    Urgent,
    Soon,
    Routine,
}

/// <summary>The single next action when intake completes. <see cref="Handoff"/> is a callback request.</summary>
public enum BookingPolicy
{
    OfferBooking,
    CaptureLead,
    Handoff,
}
