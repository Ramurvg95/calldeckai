namespace DispatchAi.Domain.Workflows;

/// <summary>
/// The declarative condition language used by definitions (question <c>when</c>, urgency rules, safety triggers).
/// It is data only: there is no way to express code or arbitrary expressions, so a definition file cannot run anything.
/// </summary>
public abstract record Condition;

/// <summary>True when every child is true. An empty list is true.</summary>
public sealed record AllCondition(IReadOnlyList<Condition> Conditions) : Condition;

/// <summary>True when at least one child is true. An empty list is false.</summary>
public sealed record AnyCondition(IReadOnlyList<Condition> Conditions) : Condition;

public sealed record NotCondition(Condition Condition) : Condition;

/// <summary>Base for conditions that test the answer to one question.</summary>
public abstract record QuestionCondition(string QuestionId) : Condition;

/// <summary>True when the question has a recorded value equal to <see cref="Value"/>, even if marked uncertain.</summary>
public sealed record EqCondition(string QuestionId, AnswerValue Value) : QuestionCondition(QuestionId);

/// <summary>True when the question has a recorded value equal to any of <see cref="Values"/>.</summary>
public sealed record InCondition(string QuestionId, IReadOnlyList<AnswerValue> Values) : QuestionCondition(QuestionId);

/// <summary>True when the question has any recorded answer, including an uncertain one.</summary>
public sealed record AnsweredCondition(string QuestionId) : QuestionCondition(QuestionId);

/// <summary>True when the question's recorded answer is marked uncertain.</summary>
public sealed record UncertainCondition(string QuestionId) : QuestionCondition(QuestionId);
