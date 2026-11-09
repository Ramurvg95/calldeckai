using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Leads;
using DispatchAi.Application.Telephony;
using DispatchAi.Domain.Safety;
using DispatchAi.Domain.Scheduling;
using DispatchAi.Domain.Transfers;
using DispatchAi.Infrastructure.Telephony.Vapi;

namespace DispatchAi.Api.Webhooks.Tools;

/// <summary>
/// <c>transfer_to_person</c> (live-transfer): the backend decides (design X2), stores a callback lead and alerts the
/// business (X3), then tells Vapi to transfer the call to the profile's number (X1). At most once per call (X4). The
/// tool takes no destination: anything in its arguments is ignored.
/// </summary>
public sealed class TransferToPersonTool(
    CallFactsReader facts,
    LeadCaptureService leads,
    IToolResultStore claims,
    CallAlertTrigger alerts,
    LiveCallControl control,
    VapiCallControl callControl,
    SafetyRuleSet safetyRules,
    TimeProvider time,
    ILogger<TransferToPersonTool> logger)
    : IVapiTool
{
    /// <summary>Spoken by Vapi while it connects the caller.</summary>
    public const string ConnectingContent = "Connecting you now. Please hold.";

    public const string CallbackReason = "Nobody can take the call right now. Say so, and offer a callback with capture_lead. Never promise when.";

    public string Name => VapiAssistantBuilder.TransferToPerson;

    public string Fallback => "The transfer could not be made. Apologise and offer a callback with capture_lead.";

    public bool ChangesState => true;

    public static string Key(string conversationId) => "transfer:" + conversationId;

    public async Task<ToolOutcome> ExecuteAsync(JsonElement arguments, ToolCallContext context, CancellationToken cancellationToken)
    {
        var conversationId = context.Conversation.Id;
        var call = await facts.ReadAsync(conversationId, cancellationToken);
        if (call.Profile is null)
        {
            return ToolOutcome.Fail(CallReplies.NotSetUp);
        }

        var attempted = await claims.GetAsync(Key(conversationId), cancellationToken) is not null;
        var decision = TransferRules.Decide(call.Profile, call.Intake.IsEscalated, attempted, time.GetUtcNow());

        if (decision is TransferRefused { Reason: TransferRefusal.SafetyEscalated })
        {
            var rule = safetyRules.Rules.Single(r => r.Id == call.Intake.EscalatedRuleId);
            return Done("safety", ToolOutcome.Ok(CallReplies.Refusal(new RefusedForSafety(rule.Id, safetyRules.Scripts[rule.ScriptId]))), context);
        }

        if (decision is TransferRefused refused)
        {
            if (refused.Reason != TransferRefusal.AlreadyAttempted)
            {
                await facts.LinkAsync(conversationId, c => c with { Transfer = new CallTransfer(TransferStatus.Refused, time.GetUtcNow(), Words(refused.Reason)) }, cancellationToken);
            }

            return Done("refused " + Words(refused.Reason), NoTransfer(refused.Reason), context);
        }

        // Claimed once per call, so concurrent or later requests in the same call cannot transfer again (X4).
        if (!await claims.TryClaimAsync(Key(conversationId), Name, cancellationToken))
        {
            return Done("refused already_attempted", NoTransfer(TransferRefusal.AlreadyAttempted), context);
        }

        var number = ((TransferAllowed)decision).Number;
        var requestedAt = time.GetUtcNow();

        // X3: the callback lead and the business's alert exist before the transfer, so an unanswered transfer still
        // reaches the business.
        if ((await facts.GetConversationAsync(conversationId, cancellationToken))?.LeadId is null
            && await leads.CaptureAsync(
                new LeadRequest(null, null, null, "Caller asked to speak to a person (transfer requested).", context.CallerNumber, conversationId),
                call.Intake, call.Definition, cancellationToken, takeWhatIsKnown: true) is LeadCaptured captured)
        {
            await facts.LinkAsync(conversationId, c => c with { LeadId = captured.Lead.Id }, cancellationToken);
        }

        await facts.LinkAsync(conversationId, c => c with { Transfer = new CallTransfer(TransferStatus.Transferring, requestedAt) }, cancellationToken);
        await alerts.NotifyAsync(conversationId, context.CallerNumber, cancellationToken);

        var result = await callControl.TransferAsync(control.ControlUrl, number, ConnectingContent, cancellationToken);
        if (result != CallControlResult.Accepted)
        {
            var reason = result == CallControlResult.NotAllowed ? "no_control_url" : "platform_failed";
            await facts.LinkAsync(conversationId, c => c with { Transfer = new CallTransfer(TransferStatus.Failed, requestedAt, reason) }, cancellationToken);
            return Done("failed " + reason, ToolOutcome.Fail(
                "The transfer could not be made. Apologise, say the team has the request and will call back, and confirm the callback number. Never promise when."), context);
        }

        return Done("transferring", ToolOutcome.Ok(new JsonObject
        {
            ["action"] = "transferring",
            ["say"] = "The call is being connected to a person now. Say nothing more.",
        }.ToJsonString()), context);
    }

    private static ToolOutcome NoTransfer(TransferRefusal reason) => ToolOutcome.Ok(new JsonObject
    {
        ["action"] = "no_transfer",
        ["reason"] = reason == TransferRefusal.AlreadyAttempted
            ? "A transfer was already tried on this call. Offer a callback with capture_lead. Never promise when."
            : CallbackReason,
    }.ToJsonString());

    /// <summary>One line per decision: the outcome only, never the number or the control URL.</summary>
    private ToolOutcome Done(string outcome, ToolOutcome reply, ToolCallContext context)
    {
        logger.LogInformation("Transfer on call {CallId}: {Outcome}.", context.Conversation.ProviderCallId, outcome);
        return reply;
    }

    private static string Words(TransferRefusal reason) => JsonNamingPolicy.SnakeCaseLower.ConvertName(reason.ToString());
}
