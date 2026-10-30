using DispatchAi.Domain.Conversations;
using DispatchAi.Infrastructure.Conversations;

namespace DispatchAi.UnitTests.Conversations;

/// <summary>conversation-history spec: outcome precedence, log masking, transcript storage limit.</summary>
public sealed class ConversationRulesTests
{
    [Theory]
    [InlineData(true, true, true, true, ConversationOutcome.SafetyEscalated)] // escalation takes precedence
    [InlineData(false, true, true, true, ConversationOutcome.Booked)]
    [InlineData(false, false, true, true, ConversationOutcome.LeadCaptured)]
    [InlineData(false, false, false, true, ConversationOutcome.InfoOnly)]
    [InlineData(false, false, false, false, ConversationOutcome.Abandoned)]
    [InlineData(true, false, false, false, ConversationOutcome.SafetyEscalated)]
    public void Outcome_follows_the_precedence_rules(bool escalated, bool booked, bool lead, bool spoke, ConversationOutcome expected) =>
        Assert.Equal(expected, OutcomeRules.Derive(escalated, booked, lead, spoke));

    [Theory]
    [InlineData("+15555550123", "***0123")]
    [InlineData("(555) 555-0123", "***0123")]
    [InlineData("123", "***")]
    [InlineData(null, "(none)")]
    public void Phone_numbers_are_masked_to_the_last_four_digits(string? phone, string expected) =>
        Assert.Equal(expected, LogMask.Phone(phone));

    private static List<TranscriptTurn> Turns(int count, int length, int seed = 7)
    {
        // Random letters compress poorly, so a long transcript really exceeds the limit after compression.
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(i => new TranscriptTurn(
            i % 2 == 0 ? Speaker.Caller : Speaker.Assistant,
            $"turn {i}: " + new string([.. Enumerable.Range(0, length).Select(_ => (char)('a' + random.Next(26)))]),
            i * 2.5))];
    }

    [Fact]
    public void Transcript_round_trips_through_compression()
    {
        var turns = Turns(20, 50);

        var (compressed, dropped) = TranscriptCodec.Encode(turns, TranscriptCodec.MaxCompressedBytes);

        Assert.Equal(0, dropped);
        Assert.Equal(turns, TranscriptCodec.Decode(new MemoryStream(compressed)));
    }

    [Fact]
    public void Oversized_transcript_keeps_the_most_recent_turns_that_fit()
    {
        var turns = Turns(2000, 400);

        var (compressed, dropped) = TranscriptCodec.Encode(turns, TranscriptCodec.MaxCompressedBytes);

        Assert.True(dropped > 0);
        Assert.True(compressed.Length <= TranscriptCodec.MaxCompressedBytes);
        var kept = TranscriptCodec.Decode(new MemoryStream(compressed));
        Assert.Equal(turns.Skip(dropped), kept);
        Assert.Equal(turns[^1], kept[^1]);

        // As few turns as possible were dropped: keeping one more would not fit.
        Assert.True(TranscriptCodec.Encode(turns.Skip(dropped - 1).ToList(), int.MaxValue).Compressed.Length > TranscriptCodec.MaxCompressedBytes);
    }
}
