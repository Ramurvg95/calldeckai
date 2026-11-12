using DispatchAi.Application.Common;
using DispatchAi.Application.Intake;
using DispatchAi.Application.Tenancy;
using DispatchAi.Application.Workflows;
using DispatchAi.Domain.Conversations;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Workflows;
using Microsoft.Extensions.Logging;

namespace DispatchAi.Application.Conversations;

/// <summary>One handled call of the current tenant (conversation-history spec).</summary>
/// <param name="CallerNumber">E.164 from the call metadata, if any.</param>
/// <param name="AppointmentId">Set by <c>book_appointment</c> during the call.</param>
/// <param name="LeadId">Set by <c>capture_lead</c> (or the life-safety lead) during the call.</param>
/// <param name="Outcome">Null until the end-of-call report is stored.</param>
/// <param name="TranscriptTruncated">The oldest turns were dropped to fit the storage limit.</param>
public sealed record Conversation(
    string Id,
    string ProviderCallId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    string? EndedReason,
    string? CallerNumber,
    string? AppointmentId,
    string? LeadId,
    ConversationOutcome? Outcome,
    IReadOnlyList<string> SafetyFlags,
    ServiceSummary? Summary,
    bool TranscriptTruncated)
{
    public double? DurationSeconds => EndedAtUtc is { } ended ? (ended - StartedAtUtc).TotalSeconds : null;

    /// <summary>The call's request to speak to a person, if any (live-transfer). At most one attempt per call.</summary>
    public CallTransfer? Transfer { get; init; }

    /// <summary>The caller agreed to a text confirming the booking (caller-confirmations design T3).</summary>
    public bool BookingTextConsent { get; init; }

    /// <summary>The caller agreed to a text confirming the callback request.</summary>
    public bool CallbackTextConsent { get; init; }

    /// <summary>Turn timing from the end-of-call report (smoother-call-turns design S6); null without metrics.</summary>
    public CallLatency? Latency { get; init; }

    /// <summary>
    /// The business's type, recorded when the call's assistant is requested (business-types design B4), so each tool
    /// call can be checked against it without another read. Null for calls from before types existed.
    /// </summary>
    public Domain.Profiles.BusinessType? BusinessType { get; init; }

    /// <summary>The menu version a restaurant call orders from, recorded when its assistant is built (phone-ordering design P2).</summary>
    public long? MenuVersion { get; init; }

    /// <summary>The order this call placed (phone-ordering design P5).</summary>
    public string? OrderId { get; init; }

    /// <summary>
    /// The caller's name, from the call's booking or callback request (dashboard-redesign design V4), so the call list
    /// can be searched by it. Personal information: never logged.
    /// </summary>
    public string? CallerName { get; init; }
}

public enum TransferStatus
{
    /// <summary>Not possible now (reason: <c>outside_hours</c>, <c>no_transfer_number</c>); a callback was offered.</summary>
    Refused,

    /// <summary>The voice platform accepted the transfer instruction.</summary>
    Transferring,

    /// <summary>The voice platform did not accept the instruction in time; a callback was offered.</summary>
    Failed,

    /// <summary>The transfer was made but nobody answered (from the end-of-call report).</summary>
    NotAnswered,
}

/// <param name="AtUtc">When the transfer was requested.</param>
public sealed record CallTransfer(TransferStatus Status, DateTimeOffset AtUtc, string? Reason = null);

/// <summary>
/// What the end-of-call report says about a transfer the tool started (live-transfer task 3.1), from Vapi's ended
/// reasons (docs.vapi.ai/calls/call-ended-reason, checked 2026-11-09). <c>assistant-forwarded-call</c> does not confirm
/// that anyone answered, so the transfer stays <see cref="TransferStatus.Transferring"/>; no-answer and busy are only
/// reported when Vapi's transfer outcome detection is on.
/// </summary>
public static class TransferEnding
{
    public static CallTransfer? Apply(CallTransfer? transfer, string? endedReason) =>
        transfer is { Status: TransferStatus.Transferring } started
            ? endedReason switch
            {
                "call.forwarding.no-answer" => started with { Status = TransferStatus.NotAnswered, Reason = "no_answer" },
                "call.forwarding.operator-busy" => started with { Status = TransferStatus.NotAnswered, Reason = "busy" },
                "customer-ended-call-during-transfer" => started with { Status = TransferStatus.NotAnswered, Reason = "caller_hung_up" },
                "call.in-progress.error-transfer-failed" => started with { Status = TransferStatus.Failed, Reason = "transfer_failed" },
                _ => started,
            }
            : transfer;
}

/// <summary>The current tenant's conversations (AP9, AP10, AP11).</summary>
public interface IConversationStore
{
    /// <summary>
    /// The conversation for a provider call id, created on first use. The call id is claimed once, platform-wide, for
    /// the current tenant; it can never be attached to another tenant.
    /// </summary>
    Task<Conversation> GetOrCreateAsync(string providerCallId, DateTimeOffset startedAtUtc, string? callerNumber, CancellationToken cancellationToken = default);

    Task<Conversation?> GetAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>The stored transcript, oldest turn first (only the most recent turns if it was truncated).</summary>
    Task<IReadOnlyList<TranscriptTurn>> GetTranscriptAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the conversation and, if given, its transcript. Returns what was stored: a transcript too large for
    /// the storage limit keeps its most recent turns and sets <see cref="Conversation.TranscriptTruncated"/>.
    /// </summary>
    Task<Conversation> SaveAsync(Conversation conversation, IReadOnlyList<TranscriptTurn>? transcript, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the current tenant's conversations, newest first (AP10). <paramref name="cursor"/> is the opaque
    /// <see cref="ConversationPage.NextCursor"/> of the previous page.
    /// </summary>
    /// <exception cref="ArgumentException">The cursor is malformed or was not issued for this tenant's list.</exception>
    Task<ConversationPage> ListAsync(int limit, string? cursor, CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="ListAsync(int, string?, CancellationToken)"/>, limited to calls that started in
    /// [<paramref name="fromUtc"/>, <paramref name="toUtc"/>) when given: a key range on the list, so only those calls are read.
    /// </summary>
    Task<ConversationPage> ListAsync(int limit, string? cursor, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default);

    /// <summary>The cursor that continues the list right after <paramref name="conversation"/> (for a page filtered in memory).</summary>
    string CursorAfter(Conversation conversation);
}

/// <param name="NextCursor">Null on the last page.</param>
public sealed record ConversationPage(IReadOnlyList<Conversation> Items, string? NextCursor);

/// <summary>
/// The parts of Vapi's <c>end-of-call-report</c> the backend uses, independent of its JSON shape (mapped in task 6.5).
/// </summary>
public sealed record EndOfCallReport(
    string ProviderCallId,
    string? CallerNumber,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndedAtUtc,
    string? EndedReason,
    IReadOnlyList<TranscriptTurn> Transcript,
    CallLatency? Latency = null);

/// <summary>
/// Stores an end-of-call report as the call's conversation (task 8.1): upsert by call id, transcript, outcome from
/// recorded facts, and a safety rescan of what the caller said. The tenant context is already set from the dialled
/// number's mapping.
/// </summary>
public sealed class ConversationIngestionService(
    IConversationStore conversations,
    IIntakeSessionStore sessions,
    TradeConfigurationService tradeConfigurations,
    SafetyRuleSet safetyRules,
    ITenantContext tenant,
    ILogger<ConversationIngestionService> logger)
{
    /// <summary>Flag for a call where the rescan found an indicator that was not escalated during the call.</summary>
    public const string SafetyReviewFlag = "safety_review";

    public async Task<Conversation> IngestAsync(EndOfCallReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        var caller = PhoneNumberNormalizer.ToE164(report.CallerNumber);
        var conversation = await conversations.GetOrCreateAsync(report.ProviderCallId, report.StartedAtUtc, caller, cancellationToken);
        var intake = (await sessions.GetAsync(conversation.Id, cancellationToken))?.State ?? IntakeState.Empty;
        var summary = SummaryBuilder.Build(intake, await EffectiveDefinitionAsync(intake, cancellationToken));

        // Rescan only what the caller said: the assistant's own safety scripts mention smoke, fire and gas.
        var callerTurns = report.Transcript.Where(t => t.Speaker == Speaker.Caller && !string.IsNullOrWhiteSpace(t.Text)).ToList();
        var missedIndicator = !intake.IsEscalated
            && SafetyScreen.Screen(safetyRules, string.Join("\n", callerTurns.Select(t => t.Text)), new Dictionary<string, Answer>()) is not null;

        IReadOnlyList<string> flags = missedIndicator ? [.. summary.SafetyFlags, SafetyReviewFlag] : summary.SafetyFlags;
        var outcome = OutcomeRules.Derive(intake.IsEscalated, conversation.AppointmentId is not null, conversation.LeadId is not null, callerTurns.Count > 0, conversation.OrderId is not null);

        var saved = await conversations.SaveAsync(conversation with
        {
            StartedAtUtc = report.StartedAtUtc,
            EndedAtUtc = report.EndedAtUtc,
            EndedReason = report.EndedReason,
            CallerNumber = caller ?? conversation.CallerNumber,
            Outcome = outcome,
            SafetyFlags = flags,
            Summary = summary,
            Transfer = TransferEnding.Apply(conversation.Transfer, report.EndedReason),
            Latency = report.Latency ?? conversation.Latency, // a repeated report without metrics keeps them
        }, report.Transcript, cancellationToken);

        // Identifiers and facts only: no transcript text, names or addresses, and the number masked (task 8.2).
        logger.LogInformation(
            "Stored call {CallId} for tenant {TenantId}: outcome {Outcome}, caller {Caller}, {TurnCount} turns, transcript truncated {Truncated}, flags {Flags}, timing {Timing}.",
            report.ProviderCallId, tenant.TenantId, outcome, LogMask.Phone(saved.CallerNumber), report.Transcript.Count, saved.TranscriptTruncated,
            string.Join(",", flags), Timing(saved.Latency));

        return saved;
    }

    /// <summary>Numbers only, for the log line (design S6), for example "2 replies, turn avg 1418 ms, slowest 1892 ms, …, model unknown".</summary>
    public static string Timing(CallLatency? latency)
    {
        if (latency is null)
        {
            return "not reported";
        }

        static string Ms(int? value) => value is { } ms ? $"{ms} ms" : "unknown";
        return $"{latency.Turns} replies, turn avg {Ms(latency.TurnAverageMs)}, slowest {Ms(latency.TurnMaxMs)}, " +
            $"transcriber {Ms(latency.TranscriberAverageMs)}, endpointing {Ms(latency.EndpointingAverageMs)}, model {Ms(latency.ModelAverageMs)}, voice {Ms(latency.VoiceAverageMs)}";
    }

    private async Task<TradeDefinition?> EffectiveDefinitionAsync(IntakeState intake, CancellationToken cancellationToken)
    {
        if (intake.Trade is null)
        {
            return null;
        }

        try
        {
            return await tradeConfigurations.GetEffectiveDefinitionAsync(intake.Trade, intake.DefinitionVersion, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            // The report must still be stored; the summary just loses its category details.
            logger.LogWarning(ex, "Effective definition unavailable for {Trade} v{Version}; storing the call without it.", intake.Trade, intake.DefinitionVersion);
            return null;
        }
    }
}
