using DispatchAi.Api.Webhooks.Tools;
using DispatchAi.Application.Assistant;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Application.Common;
using DispatchAi.Application.Conversations;
using DispatchAi.Application.Telephony;
using DispatchAi.Application.Tenancy;
using DispatchAi.Infrastructure.Telephony.Vapi;
using Microsoft.Extensions.Options;

namespace DispatchAi.Api.Webhooks;

/// <summary>
/// Sets the request's tenant from the dialled number (AP1, design D6): the active mapping for the call's Vapi
/// phone-number id. Nothing the caller or the model supplies (tool arguments included) is ever used to choose the tenant.
/// </summary>
public sealed class VapiTenantResolver(IPhoneNumberStore numbers, ITenantContext tenant, ILogger<VapiTenantResolver> logger)
{
    /// <summary>The provider recorded on Vapi number mappings (seed/demo-tenant.json).</summary>
    public const string Provider = "vapi";

    /// <summary>The number the caller dialled (E.164), once resolved: the business's number in caller texts.</summary>
    public string? DialledNumber { get; private set; }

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
        DialledNumber = mapping.E164;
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
public sealed class VapiAssistantRequestHandler(
    VapiTenantResolver tenants,
    VapiConversations conversations,
    AssistantService assistants,
    IConversationStore conversationStore,
    IOptions<VapiWebhookOptions> webhook,
    IOptions<VapiAssistantOptions> assistantOptions,
    VapiKeyTerms keyTerms,
    ILogger<VapiAssistantRequestHandler> logger)
    : IVapiMessageHandler<VapiAssistantRequest>
{
    /// <summary>
    /// Spoken by Vapi for an unknown number (Vapi's <c>{ "error": ... }</c> response, documented as "an error message to
    /// be spoken to the caller"; whether Vapi then ends the call is unverified).
    /// </summary>
    public const string UnknownNumberMessage = "Sorry, this number is not set up to take calls right now. Please try again later. Goodbye.";

    /// <summary>Spoken when the number is known but no assistant can be built (no profile, or the API is misconfigured).</summary>
    public const string NotReadyMessage = "Sorry, our assistant is not available right now. Please call back later. Goodbye.";

    public async Task<IResult> HandleAsync(VapiAssistantRequest message, CancellationToken cancellationToken)
    {
        // Vapi waits 7.5 s for the assistant (design D2): with storage down, decline politely well before that.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromMilliseconds(webhook.Value.AssistantBudgetMilliseconds));
        try
        {
            return await BuildAsync(message, budget.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(
                "Storage unavailable while building the assistant for call {CallId} ({ExceptionType}); declined.",
                message.ProviderCallId, exception.GetType().Name);
            return Results.Json(new { error = NotReadyMessage });
        }
    }

    private async Task<IResult> BuildAsync(VapiAssistantRequest message, CancellationToken cancellationToken)
    {
        if (!await tenants.TryResolveAsync(message, cancellationToken))
        {
            return Results.Json(new { error = UnknownNumberMessage });
        }

        if (await conversations.GetOrCreateAsync(message, cancellationToken) is not { } conversation)
        {
            logger.LogWarning("Vapi assistant-request without a usable call id; declined.");
            return Results.Json(new { error = UnknownNumberMessage });
        }

        var settings = webhook.Value;
        if (string.IsNullOrWhiteSpace(settings.PublicBaseUrl) || string.IsNullOrWhiteSpace(settings.WebhookSecret))
        {
            logger.LogError("Vapi:PublicBaseUrl or Vapi:WebhookSecret is not configured; call {CallId} declined.", message.ProviderCallId);
            return Results.Json(new { error = NotReadyMessage });
        }

        var plan = await assistants.BuildAsync(conversation.CallerNumber, cancellationToken);

        // business-types design B4: the call's tool calls are checked against this, read with the conversation.
        // phone-ordering design P2: a restaurant call also keeps the menu version that was live when it started.
        if (plan.Type is { } type && (conversation.BusinessType != type || conversation.MenuVersion != plan.MenuVersion))
        {
            await conversationStore.SaveAsync(conversation with { BusinessType = type, MenuVersion = plan.MenuVersion }, null, cancellationToken);
        }

        if (plan.Assistant is not { } planned)
        {
            logger.LogWarning("The tenant for call {CallId} has no business profile, or its business type cannot take calls yet; declined.", message.ProviderCallId);
            return Results.Json(new { error = NotReadyMessage });
        }

        var toolServerUrl = settings.PublicBaseUrl.TrimEnd('/') + VapiWebhookEndpoint.Path;
        // call-quality: a restaurant listens for its own dish words instead of the trades' danger words.
        var terms = planned.KeyTerms is { Count: > 0 } menuTerms ? new VapiKeyTerms(menuTerms) : keyTerms;
        return Results.Json(VapiAssistantBuilder.Build(planned.Prompt, assistantOptions.Value, toolServerUrl, settings.WebhookSecret, terms, planned.Tools));
    }
}

/// <summary><c>tool-calls</c>: one result per call, always HTTP 200 (the tools run in <see cref="VapiToolDispatcher"/>).</summary>
public sealed class VapiToolCallsHandler(
    VapiTenantResolver tenants,
    VapiConversations conversations,
    VapiToolDispatcher dispatcher,
    IOptions<VapiWebhookOptions> options,
    ILogger<VapiToolCallsHandler> logger)
    : IVapiMessageHandler<VapiToolCalls>
{
    public const string UnknownNumberError = "This phone number is not set up. Apologise, tell the caller to try again later, and end the call.";

    public async Task<IResult> HandleAsync(VapiToolCalls message, CancellationToken cancellationToken)
    {
        // Routing reads storage too (tenant mapping, conversation). It gets the same budget as a tool, and if storage is
        // down every call still gets HTTP 200 and a usable answer (task 7.6), instead of a 500 long after Vapi gave up.
        Application.Conversations.Conversation? conversation;
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            budget.CancelAfter(TimeSpan.FromMilliseconds(options.Value.ToolBudgetMilliseconds));
            try
            {
                if (!await tenants.TryResolveAsync(message, budget.Token))
                {
                    return VapiToolDispatcher.Errors(message, UnknownNumberError);
                }

                conversation = await conversations.GetOrCreateAsync(message, budget.Token);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(
                    "Storage unavailable while routing tool calls for call {CallId} ({ExceptionType}); answered without storage.",
                    message.ProviderCallId, exception.GetType().Name);
                return dispatcher.WithoutStorage(message);
            }
        }

        if (conversation is null)
        {
            logger.LogWarning("Vapi tool-calls without a usable call id; every call answered with an error.");
            return VapiToolDispatcher.Errors(message, UnknownNumberError);
        }

        return await dispatcher.DispatchAsync(message, conversation, cancellationToken);
    }
}

/// <summary>
/// <c>end-of-call-report</c>: stored as the call's conversation (task 8.1) for a known number, then the call's business alerts
/// are completed; ignored otherwise.
/// </summary>
public sealed class VapiEndOfCallReportHandler(
    VapiTenantResolver tenants, ConversationIngestionService ingestion, CallAlertTrigger alerts, Application.Callbacks.CallbackService callbacks, ILogger<VapiEndOfCallReportHandler> logger)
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

        var conversation = await ingestion.IngestAsync(report, cancellationToken);

        // kitchen-callbacks: a restaurant call that took items but placed no order, or did not reach a person.
        await callbacks.AfterCallAsync(conversation, cancellationToken);

        // Retries failed alerts and creates any the call should have but does not (design N3).
        await alerts.NotifyAsync(conversation.Id, conversation.CallerNumber, cancellationToken);
        return VapiMessageRouter.Acknowledge();
    }
}
