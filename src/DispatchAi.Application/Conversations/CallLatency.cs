namespace DispatchAi.Application.Conversations;

/// <summary>One turn's timing as the voice platform reported it, in milliseconds.</summary>
/// <param name="Unmeasured">Components the platform did not measure on this turn: <c>transcriber</c>, <c>endpointing</c>, <c>model</c>, <c>voice</c>.</param>
public sealed record TurnTiming(double Turn, double Transcriber, double Endpointing, double Model, double Voice, IReadOnlyList<string>? Unmeasured);

/// <summary>
/// A call's turn timing (smoother-call-turns design S6), in whole milliseconds. A null average means no turn measured
/// that component ("unknown"), which is not the same as 0 ms.
/// </summary>
/// <param name="Turns">Turns the platform reported, measured or not.</param>
public sealed record CallLatency(
    int Turns,
    int? TurnAverageMs,
    int? TurnMaxMs,
    int? TranscriberAverageMs,
    int? EndpointingAverageMs,
    int? ModelAverageMs,
    int? VoiceAverageMs)
{
    /// <summary>
    /// Follows Vapi's rules (API reference, checked 2026-11-09): when <paramref name="unmeasuredTracked"/> is true a
    /// component is unmeasured only if listed in <see cref="TurnTiming.Unmeasured"/>; on older reports (flag absent) a
    /// 0 may mean "not measured", so 0 is left out. A turn's total "is not a real measurement either when unmeasured
    /// lists transcriber".
    /// </summary>
    public static CallLatency? From(IReadOnlyList<TurnTiming>? turns, bool unmeasuredTracked)
    {
        if (turns is not { Count: > 0 })
        {
            return null;
        }

        bool Measured(TurnTiming turn, string component, double value) =>
            unmeasuredTracked ? !(turn.Unmeasured?.Contains(component, StringComparer.Ordinal) ?? false) : value > 0;

        var totals = turns.Where(t => Measured(t, "transcriber", t.Turn) && t.Turn > 0).Select(t => t.Turn).ToList();
        return new CallLatency(
            turns.Count,
            Average(totals),
            totals.Count > 0 ? (int)Math.Round(totals.Max(), MidpointRounding.AwayFromZero) : null,
            Average([.. turns.Where(t => Measured(t, "transcriber", t.Transcriber)).Select(t => t.Transcriber)]),
            Average([.. turns.Where(t => Measured(t, "endpointing", t.Endpointing)).Select(t => t.Endpointing)]),
            Average([.. turns.Where(t => Measured(t, "model", t.Model)).Select(t => t.Model)]),
            Average([.. turns.Where(t => Measured(t, "voice", t.Voice)).Select(t => t.Voice)]));
    }

    private static int? Average(IReadOnlyList<double> values) =>
        values.Count > 0 ? (int)Math.Round(values.Average(), MidpointRounding.AwayFromZero) : null;
}
