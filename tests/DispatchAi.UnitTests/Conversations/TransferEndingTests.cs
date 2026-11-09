using DispatchAi.Application.Conversations;

namespace DispatchAi.UnitTests.Conversations;

/// <summary>Live-transfer task 3.1: a started transfer's outcome from Vapi's ended reason.</summary>
public sealed class TransferEndingTests
{
    private static readonly CallTransfer Started = new(TransferStatus.Transferring, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("call.forwarding.no-answer", TransferStatus.NotAnswered, "no_answer")]
    [InlineData("call.forwarding.operator-busy", TransferStatus.NotAnswered, "busy")]
    [InlineData("customer-ended-call-during-transfer", TransferStatus.NotAnswered, "caller_hung_up")]
    [InlineData("call.in-progress.error-transfer-failed", TransferStatus.Failed, "transfer_failed")]
    [InlineData("assistant-forwarded-call", TransferStatus.Transferring, null)] // started; whether anyone answered is unknown
    [InlineData("customer-ended-call", TransferStatus.Transferring, null)]
    [InlineData(null, TransferStatus.Transferring, null)]
    public void A_started_transfer_takes_its_outcome_from_the_ended_reason(string? endedReason, TransferStatus status, string? reason)
    {
        var ended = TransferEnding.Apply(Started, endedReason)!;

        Assert.Equal((status, reason, Started.AtUtc), (ended.Status, ended.Reason, ended.AtUtc));
    }

    [Fact]
    public void Refused_failed_or_missing_transfers_are_left_alone()
    {
        var refused = new CallTransfer(TransferStatus.Refused, DateTimeOffset.UnixEpoch, "outside_hours");
        var failed = new CallTransfer(TransferStatus.Failed, DateTimeOffset.UnixEpoch, "platform_failed");

        Assert.Equal(refused, TransferEnding.Apply(refused, "call.forwarding.no-answer"));
        Assert.Equal(failed, TransferEnding.Apply(failed, "call.forwarding.no-answer"));
        Assert.Null(TransferEnding.Apply(null, "call.forwarding.no-answer"));
    }
}
