using DispatchAi.Application.Conversations;

namespace DispatchAi.UnitTests.Conversations;

/// <summary>Smoother-call-turns task 3.1: a call's turn timing from Vapi's per-turn latencies (design S6).</summary>
public sealed class CallLatencyTests
{
    [Fact]
    public void No_metrics_means_no_timing()
    {
        Assert.Null(CallLatency.From(null, unmeasuredTracked: false));
        Assert.Null(CallLatency.From([], unmeasuredTracked: true));
    }

    [Fact]
    public void Tracked_reports_leave_out_only_what_each_turn_lists_as_unmeasured()
    {
        var latency = CallLatency.From(
        [
            new TurnTiming(1000, 300, 100, 400, 0, null), // voice measured as 0 ms: a real value on a tracked report
            new TurnTiming(0, 0, 120, 600, 200, ["transcriber"]), // the total is not real without the transcriber
            new TurnTiming(2000, 500, 0, 0, 300, ["endpointing", "model"]),
        ], unmeasuredTracked: true)!;

        Assert.Equal(new CallLatency(3, 1500, 2000, 400, 110, 500, 167), latency);
    }

    [Fact]
    public void Untracked_reports_treat_zero_as_not_measured()
    {
        var latency = CallLatency.From([new TurnTiming(1200, 0, 100, 0, 0, null), new TurnTiming(800, 200, 0, 0, 0, null)], unmeasuredTracked: false)!;

        Assert.Equal(new CallLatency(2, 1000, 1200, 200, 100, null, null), latency);
    }

    [Fact]
    public void A_call_where_nothing_was_measured_has_turns_but_unknown_times() =>
        Assert.Equal(new CallLatency(1, null, null, null, null, null, null),
            CallLatency.From([new TurnTiming(0, 0, 0, 0, 0, ["transcriber", "endpointing", "model", "voice"])], unmeasuredTracked: true));
}
