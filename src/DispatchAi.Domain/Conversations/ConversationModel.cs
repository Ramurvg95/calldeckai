namespace DispatchAi.Domain.Conversations;

public enum Speaker
{
    Caller,
    Assistant,
}

/// <param name="OffsetSeconds">Seconds from the start of the call.</param>
public sealed record TranscriptTurn(Speaker Speaker, string Text, double OffsetSeconds);

/// <summary>How a call ended up (conversation-history spec), derived from facts the backend recorded.</summary>
public enum ConversationOutcome
{
    SafetyEscalated,
    Booked,
    LeadCaptured,
    InfoOnly,
    Abandoned,

    /// <summary>A restaurant call placed an order (phone-ordering).</summary>
    OrderPlaced,
}

public static class OutcomeRules
{
    /// <summary>
    /// The first rule that applies: safety escalation, then booking, then lead, then "the caller spoke", else
    /// abandoned. Never taken from anything the model summarised.
    /// </summary>
    public static ConversationOutcome Derive(bool escalated, bool appointmentCreated, bool leadCreated, bool callerSpoke, bool orderPlaced = false) =>
        escalated ? ConversationOutcome.SafetyEscalated
        : orderPlaced ? ConversationOutcome.OrderPlaced
        : appointmentCreated ? ConversationOutcome.Booked
        : leadCreated ? ConversationOutcome.LeadCaptured
        : callerSpoke ? ConversationOutcome.InfoOnly
        : ConversationOutcome.Abandoned;
}

/// <summary>Personal data made safe for logs (conversation-history spec).</summary>
public static class LogMask
{
    /// <summary>Only the last 4 digits survive: <c>+15555550123</c> becomes <c>***0123</c>.</summary>
    public static string Phone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return "(none)";
        }

        var digits = new string([.. phone.Where(char.IsAsciiDigit)]);
        return digits.Length <= 4 ? "***" : "***" + digits[^4..];
    }
}
