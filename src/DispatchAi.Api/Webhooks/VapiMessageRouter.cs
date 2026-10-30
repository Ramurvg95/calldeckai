using DispatchAi.Infrastructure.Telephony.Vapi;

namespace DispatchAi.Api.Webhooks;

/// <summary>Handles one Vapi message type. The implementations are in <c>VapiMessageHandlers.cs</c>.</summary>
public interface IVapiMessageHandler<in TMessage>
    where TMessage : VapiMessage
{
    Task<IResult> HandleAsync(TMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Dispatches a parsed message to the handler for its type (design D2). Only <c>assistant-request</c>,
/// <c>tool-calls</c> and <c>end-of-call-report</c> are handled; every other type is acknowledged with <c>{}</c> and
/// has no side effects (voice-agent-integration spec, "Messages are routed by type").
/// </summary>
public sealed class VapiMessageRouter(IServiceProvider services)
{
    public static IResult Acknowledge() => Results.Json(new { });

    public Task<IResult> RouteAsync(VapiMessage message, CancellationToken cancellationToken) => message switch
    {
        VapiAssistantRequest request => DispatchAsync(request, cancellationToken),
        VapiToolCalls toolCalls => DispatchAsync(toolCalls, cancellationToken),
        VapiEndOfCallReport report => DispatchAsync(report, cancellationToken),
        _ => Task.FromResult(Acknowledge()),
    };

    private Task<IResult> DispatchAsync<TMessage>(TMessage message, CancellationToken cancellationToken)
        where TMessage : VapiMessage =>
        services.GetRequiredService<IVapiMessageHandler<TMessage>>().HandleAsync(message, cancellationToken);
}
