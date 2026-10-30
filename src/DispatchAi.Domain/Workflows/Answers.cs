namespace DispatchAi.Domain.Workflows;

/// <summary>
/// A value the caller gave for a question. Choice answers are option ids and compare ordinally,
/// so <c>"ceiling"</c> never equals <c>"Ceiling"</c>; normalising what the caller said is the engine's job.
/// </summary>
public abstract record AnswerValue
{
    public static AnswerValue Of(bool value) => new BooleanValue(value);

    public static AnswerValue Of(string value) => new TextValue(value);
}

public sealed record BooleanValue(bool Value) : AnswerValue;

public sealed record TextValue(string Value) : AnswerValue;

/// <summary>
/// A recorded answer. An uncertain answer ("not sure") still counts as answered so the question is not asked
/// again; it may carry a best guess, or no value at all.
/// </summary>
public sealed record Answer
{
    private Answer(AnswerValue? value, bool isUncertain)
    {
        Value = value;
        IsUncertain = isUncertain;
    }

    /// <summary>The value given, or null when the caller was unsure and offered no guess.</summary>
    public AnswerValue? Value { get; }

    public bool IsUncertain { get; }

    public static Answer Certain(AnswerValue value) => new(value ?? throw new ArgumentNullException(nameof(value)), false);

    public static Answer Uncertain(AnswerValue? bestGuess = null) => new(bestGuess, true);
}
