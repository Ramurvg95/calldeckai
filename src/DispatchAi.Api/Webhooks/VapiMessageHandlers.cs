using DispatchAi.Application.Common;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Telephony.Vapi;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// Sets the request's tenant from the dialled number (AP1, design D6): the active mapping for the call's Vapi
/// phone-number id. Nothing the caller or the model supplies (tool arguments included) is ever used to choose the tenant.
/// </summary>
public sealed class VapiTenantResolver(IPhoneNumberStore numbers, ITenantContext tenant, ILogger<VapiTenantResolver> logger)
{
    /// <summary>The provider recorded on Vapi number mappings (seed/demo-tenant.json).</summary>
    public const string Provider = "vapi";

    /// <summary>
    /// True, with the tenant context set, if the message is for an active number. False for a missing, unknown or
    /// deactivated number; the warning names the message type, the number's Vapi id and the call id, never the caller.
    /// </summary>
    public async Task<bool> TryResolveAsync(VapiMessage message, CancellationToken cancellationToken)
    {
        var mapping = message.PhoneNumberId is { Length: > 0 } numberId
            ? await numbers.FindActiveAsync(Provider, numberId, cancellationToken)
            : null;
        if (mapping is null)
        {
            logger.LogWarning(
                "Vapi {MessageType} for an unknown or inactive phone number id {PhoneNumberId} (call {CallId}); not routed to any tenant.",
                message.Type, message.PhoneNumberId ?? "(none)", message.ProviderCallId ?? "(none)");
            return false;
        }

        tenant.Set(mapping.TenantId);
        return true;
    }
}

/// <summary>Get-or-create of the call's conversation (AP9) for the tenant already resolved, from any message of the call.</summary>
public sealed class VapiConversations(IConversationStore conversations, TimeProvider clock)
{
    /// <summary>
    /// The conversation for the message's call, or null if the call id cannot be used (missing, contains '#', or over
    /// 128 characters).
    /// </summary>
    public async Task<Conversation?> GetOrCreateAsync(VapiMessage message, CancellationToken cancellationToken)
    {
        if (!IsUsableCallId(message.ProviderCallId))
        {
            return null;
        }

        var callId = message.ProviderCallId!;
        var started = message.Call?.CreatedAt
            ?? (message.Timestamp is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : clock.GetUtcNow());
        return await conversations.GetOrCreateAsync(callId, started, PhoneNumberNormalizer.ToE164(message.CallerNumber), cancellationToken);
    }

    /// <summary>The store's rule for provider call ids (it rejects any other).</summary>
    public static bool IsUsableCallId(string? callId) => callId is { Length: > 0 and <= 128 } && !callId.Contains('#');
}

/// <summary><c>assistant-request</c>: answered with the tenant's assistant (task 7.1) or, for an unknown number, a spoken error.</summary>
public sealed class VapiAssistantRequestHandler(VapiTenantResolver tenants, VapiConversations conversations, ILogger<VapiAssistantRequestHandler> logger)
    : IVapiMessageHandler<VapiAssistantRequest>
{
    /// <summary>
    /// Spoken by Vapi for an unknown number (Vapi's <c>{ "error": ... }</c> response, documented as "an error message to
    /// be spoken to the caller"; whether Vapi then ends the call is unverified).
    /// </summary>
    public const string UnknownNumberMessage = "Sorry, this number is not set up to take calls right now. Please try again later. Goodbye.";

    /// <summary>TEMPORARY until task 7.1 builds the tenant's assistant: the call is declined politely.</summary>
    public const string NotReadyMessage = "Sorry, our assistant is not available yet. Please call back later. Goodbye.";

    public async Task<IResult> HandleAsync(VapiAssistantRequest message, CancellationToken cancellationToken)
    {
        if (!await tenants.TryResolveAsync(message, cancellationToken))
        {
            return Results.Json(new { error = UnknownNumberMessage });
        }

        if (await conversations.GetOrCreateAsync(message, cancellationToken) is null)
        {
            logger.LogWarning("Vapi assistant-request without a usable call id; declined.");
            return Results.Json(new { error = UnknownNumberMessage });
        }

        return Results.Json(new { error = NotReadyMessage });
    }
}

/// <summary><c>tool-calls</c>: one result per call, always HTTP 200 (the tool dispatcher itself is task 7.2).</summary>
public sealed class VapiToolCallsHandler(VapiTenantResolver tenants, VapiConversations conversations, ILogger<VapiToolCallsHandler> logger)
    : IVapiMessageHandler<VapiToolCalls>
{
    public const string UnknownNumberError = "This phone number is not set up. Apologise, tell the caller to try again later, and end the call.";

    /// <summary>TEMPORARY until task 7.2 adds the tool dispatcher.</summary>
    public const string NotAvailableError = "This tool is not available yet. Apologise and offer a callback.";

    public async Task<IResult> HandleAsync(VapiToolCalls message, CancellationToken cancellationToken)
    {
        if (!await tenants.TryResolveAsync(message, cancellationToken))
        {
            return Errors(message, UnknownNumberError);
        }

        if (await conversations.GetOrCreateAsync(message, cancellationToken) is null)
        {
            logger.LogWarning("Vapi tool-calls without a usable call id; every call answered with an error.");
            return Errors(message, UnknownNumberError);
        }

        return Errors(message, NotAvailableError);
    }

    private static IResult Errors(VapiToolCalls message, string error) =>
        Results.Json(new { results = message.ToolCallList.Select(call => new { toolCallId = call.Id, error }) });
}

/// <summary><c>end-of-call-report</c>: stored as the call's conversation (task 8.1) for a known number; ignored otherwise.</summary>
public sealed class VapiEndOfCallReportHandler(VapiTenantResolver tenants, ConversationIngestionService ingestion, ILogger<VapiEndOfCallReportHandler> logger)
    : IVapiMessageHandler<VapiEndOfCallReport>
{
    public async Task<IResult> HandleAsync(VapiEndOfCallReport message, CancellationToken cancellationToken)
    {
        if (!await tenants.TryResolveAsync(message, cancellationToken))
        {
            return VapiMessageRouter.Acknowledge();
        }

        if (!VapiConversations.IsUsableCallId(message.ProviderCallId))
        {
            logger.LogWarning("Vapi end-of-call-report without a usable call id; not stored.");
            return VapiMessageRouter.Acknowledge();
        }

        EndOfCallReport report;
        try
        {
            report = message.ToEndOfCallReport();
        }
        catch (VapiMessageFormatException exception)
        {
            logger.LogWarning("Vapi end-of-call-report not stored: {Reason}", exception.Message);
            return VapiMessageRouter.Acknowledge();
        }

        await ingestion.IngestAsync(report, cancellationToken);
        return VapiMessageRouter.Acknowledge();
    }
}
