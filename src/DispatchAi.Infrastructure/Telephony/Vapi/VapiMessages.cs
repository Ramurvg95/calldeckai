using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DispatchAi.Application.Conversations;
using DispatchAi.Domain.Conversations;

namespace DispatchAi.Infrastructure.Telephony.Vapi;

/// <summary>
/// One Vapi webhook message (<c>message</c> in the body), with only the fields the backend uses. Field paths were
/// confirmed from real calls (design D2, fixtures in <c>tests/DispatchAi.IntegrationTests/Fixtures/vapi/</c>); every
/// other field is ignored, so new Vapi fields cannot break parsing.
/// </summary>
/// <remarks>
/// Raw bodies are never logged or stored: Vapi echoes the tools' <c>server.headers</c> (the webhook secret) in
/// <c>message.assistant</c>, and sends live-call control URLs in <c>message.call.monitor</c>.
/// </remarks>
public abstract record VapiMessage
{
    public string Type { get; init; } = "";

    /// <summary>When Vapi sent the message, in Unix milliseconds.</summary>
    public long? Timestamp { get; init; }

    public VapiCall? Call { get; init; }

    public VapiPhoneNumber? PhoneNumber { get; init; }

    public VapiCustomer? Customer { get; init; }

    public string? ProviderCallId => Call?.Id;

    /// <summary>The dialled number's Vapi id, which selects the tenant (task 6.6). Both paths carry the same value.</summary>
    public string? PhoneNumberId => Call?.PhoneNumberId ?? PhoneNumber?.Id;

    /// <summary>The caller's number as Vapi sent it (E.164 for phone calls). Personal information: never log it unmasked.</summary>
    public string? CallerNumber => Customer?.Number ?? Call?.Customer?.Number;
}

public sealed record VapiAssistantRequest : VapiMessage;

public sealed record VapiToolCalls : VapiMessage
{
    /// <summary>
    /// The calls to answer, one result each. Vapi also sends them as <c>toolCalls</c> and inside
    /// <c>toolWithToolCallList</c>; <c>toolCallList</c> is the documented one.
    /// </summary>
    public IReadOnlyList<VapiToolCall> ToolCallList { get; init; } = [];

    /// <summary>
    /// The live call's control URL (<c>message.call.monitor.controlUrl</c>), used to transfer the call (live-transfer
    /// design X5). It controls a live call: used once, never logged or stored. A method, not a property, so that the
    /// record's generated <c>ToString</c> never prints it.
    /// </summary>
    public string? ControlUrl() => Call?.Monitor?.ControlUrl;
}

public sealed record VapiEndOfCallReport : VapiMessage
{
    public DateTimeOffset? StartedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    public string? EndedReason { get; init; }

    public VapiArtifact? Artifact { get; init; }

    /// <summary>
    /// The report as the application uses it. Only the caller's and the assistant's turns are kept: the system prompt
    /// and the tool calls and results in <c>artifact.messages</c> are not part of the conversation.
    /// </summary>
    /// <exception cref="VapiMessageFormatException">The report has no call id.</exception>
    public EndOfCallReport ToEndOfCallReport()
    {
        var callId = ProviderCallId is { Length: > 0 } id ? id : throw new VapiMessageFormatException("The end-of-call report has no call id.");
        var sent = Timestamp is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : (DateTimeOffset?)null;
        var ended = EndedAt ?? sent ?? StartedAt ?? Call?.CreatedAt
            ?? throw new VapiMessageFormatException("The end-of-call report has no time.");

        var transcript = (Artifact?.Messages ?? [])
            .Where(m => !string.IsNullOrWhiteSpace(m.Message))
            .Select(m => m.Role switch
            {
                "user" => new TranscriptTurn(Speaker.Caller, m.Message!.Trim(), m.SecondsFromStart ?? 0),
                "bot" or "assistant" => new TranscriptTurn(Speaker.Assistant, m.Message!.Trim(), m.SecondsFromStart ?? 0),
                _ => null,
            })
            .OfType<TranscriptTurn>()
            .ToList();

        var metrics = Artifact?.PerformanceMetrics;
        var latency = CallLatency.From(
            metrics?.TurnLatencies?.Select(t => new TurnTiming(t.TurnLatency, t.TranscriberLatency, t.EndpointingLatency, t.ModelLatency, t.VoiceLatency, t.Unmeasured)).ToList(),
            metrics?.TurnLatencyUnmeasuredTracked ?? false);

        return new EndOfCallReport(callId, CallerNumber, StartedAt ?? Call?.CreatedAt ?? ended, ended, EndedReason, transcript, latency);
    }
}

/// <summary>Any other message type (status, speech and conversation updates, …): acknowledged with <c>{}</c> and ignored.</summary>
public sealed record VapiUnhandledMessage : VapiMessage;

public sealed record VapiCall
{
    public string? Id { get; init; }

    public string? PhoneNumberId { get; init; }

    /// <summary><c>inboundPhoneCall</c> for calls to our number.</summary>
    public string? Type { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public VapiCustomer? Customer { get; init; }

    public VapiCallMonitor? Monitor { get; init; }
}

/// <summary><c>call.monitor</c>: URLs that listen to or control the live call. Secrets: never logged or stored.</summary>
public sealed record VapiCallMonitor
{
    public string? ControlUrl { get; init; }

    /// <summary>Records print every property; this one must never print its URL.</summary>
    public override string ToString() => "VapiCallMonitor { ControlUrl = [redacted] }";
}

public sealed record VapiPhoneNumber
{
    public string? Id { get; init; }
}

public sealed record VapiCustomer
{
    public string? Number { get; init; }
}

public sealed record VapiToolCall
{
    public string Id { get; init; } = "";

    public VapiToolFunction Function { get; init; } = new();
}

public sealed record VapiToolFunction
{
    public string Name { get; init; } = "";

    /// <summary>
    /// The arguments as Vapi sent them: a JSON object in <c>tool-calls</c> (confirmed), but a JSON string in
    /// <c>artifact.messages</c>. Read them through <see cref="ArgumentsObject"/>.
    /// </summary>
    public JsonElement Arguments { get; init; }

    /// <summary>The arguments as a JSON object, whichever encoding Vapi used; an empty object if there are none or they are not an object.</summary>
    public JsonElement ArgumentsObject()
    {
        if (Arguments.ValueKind == JsonValueKind.Object)
        {
            return Arguments;
        }

        if (Arguments.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var document = JsonDocument.Parse(Arguments.GetString()!);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return document.RootElement.Clone();
                }
            }
            catch (JsonException)
            {
                // Not JSON: treated as no arguments, so the tool reports its missing fields.
            }
        }

        return EmptyObject;
    }

    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();
}

public sealed record VapiArtifact
{
    public IReadOnlyList<VapiArtifactMessage> Messages { get; init; } = [];

    /// <summary>Turn timing measured on Vapi's servers (smoother-call-turns design S6); absent on some reports.</summary>
    public VapiPerformanceMetrics? PerformanceMetrics { get; init; }
}

/// <summary><c>artifact.performanceMetrics</c> (Vapi API reference, checked 2026-11-09; present in the recorded fixtures).</summary>
public sealed record VapiPerformanceMetrics
{
    public IReadOnlyList<VapiTurnLatency>? TurnLatencies { get; init; }

    /// <summary>True when each turn lists what it did not measure; absent on older reports, where 0 may mean "not measured".</summary>
    public bool? TurnLatencyUnmeasuredTracked { get; init; }
}

/// <summary>One turn's latency components, in milliseconds.</summary>
public sealed record VapiTurnLatency
{
    public double TurnLatency { get; init; }

    public double TranscriberLatency { get; init; }

    public double EndpointingLatency { get; init; }

    public double ModelLatency { get; init; }

    public double VoiceLatency { get; init; }

    public IReadOnlyList<string>? Unmeasured { get; init; }
}

/// <summary>One entry of <c>artifact.messages</c>: roles <c>system</c>, <c>bot</c>, <c>user</c>, <c>tool_calls</c> and <c>tool_call_result</c>.</summary>
public sealed record VapiArtifactMessage
{
    public string Role { get; init; } = "";

    public string? Message { get; init; }

    public double? SecondsFromStart { get; init; }
}

/// <summary>A handled message type whose fields do not have the expected shape.</summary>
public sealed class VapiMessageFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads <c>message.type</c> and builds the matching <see cref="VapiMessage"/>.</summary>
public static class VapiMessageParser
{
    public const string AssistantRequest = "assistant-request";
    public const string ToolCalls = "tool-calls";
    public const string EndOfCallReport = "end-of-call-report";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>Parses a webhook body (the root object). A body without a message or a type is an unhandled message.</summary>
    /// <exception cref="VapiMessageFormatException">A handled message type has fields of the wrong shape.</exception>
    public static VapiMessage Parse(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            return new VapiUnhandledMessage();
        }

        var type = message.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
        try
        {
            VapiMessage? parsed = type switch
            {
                AssistantRequest => message.Deserialize<VapiAssistantRequest>(Options),
                ToolCalls => message.Deserialize<VapiToolCalls>(Options),
                EndOfCallReport => message.Deserialize<VapiEndOfCallReport>(Options),
                _ => null,
            };
            return parsed ?? new VapiUnhandledMessage { Type = type };
        }
        catch (JsonException exception)
        {
            // The exception names the JSON path, never the value.
            throw new VapiMessageFormatException($"The {type} message has an unexpected shape at {exception.Path}.", exception);
        }
    }
}
