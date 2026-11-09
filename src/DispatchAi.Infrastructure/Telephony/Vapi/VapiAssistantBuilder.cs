using System.Text.Json.Nodes;
using DispatchAi.Application.Assistant;

namespace DispatchAi.Infrastructure.Telephony.Vapi;

/// <summary>The model the assistant runs on (section <c>Vapi:Assistant</c>).</summary>
public sealed class VapiAssistantOptions
{
    public const string SectionName = "Vapi:Assistant";

    public string ModelProvider { get; set; } = "openai";

    public string Model { get; set; } = "gpt-4o-mini";
}

/// <summary>
/// Renders an <see cref="AssistantPrompt"/> as Vapi's transient assistant, the answer to <c>assistant-request</c>
/// (design D4; shape confirmed on real calls, design D2).
/// </summary>
public static class VapiAssistantBuilder
{
    public const string IntakeUpdate = "intake_update";
    public const string CheckAvailability = "check_availability";
    public const string BookAppointment = "book_appointment";
    public const string CaptureLead = "capture_lead";
    public const string TransferToPerson = "transfer_to_person";

    /// <summary>
    /// The only server messages the assistant subscribes to (design D2: Vapi honours the list; without it every turn
    /// sends speech and conversation updates). <c>assistant-request</c> is sent regardless, from the phone number.
    /// </summary>
    public static readonly IReadOnlyList<string> ServerMessages = ["tool-calls", "end-of-call-report"];

    /// <summary>Said by the assistant only at the end of a call (the prompt tells it so); Vapi then hangs up.</summary>
    public static readonly IReadOnlyList<string> EndCallPhrases = ["goodbye"];

    /// <param name="toolServerUrl">Absolute URL of this backend's webhook, which every tool calls.</param>
    /// <param name="webhookSecret">
    /// Sent in each tool's <c>server.headers</c>: Vapi attaches the org credential only to URLs from saved configuration
    /// (design D4). Vapi echoes it back in later payloads, so raw bodies are never logged or stored (design D2).
    /// </param>
    public static JsonObject Build(AssistantPrompt prompt, VapiAssistantOptions options, string toolServerUrl, string webhookSecret)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolServerUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(webhookSecret);

        JsonObject Server() => new()
        {
            ["url"] = toolServerUrl,
            ["headers"] = new JsonObject { [VapiHeaders.Secret] = webhookSecret },
        };

        JsonObject Tool(string name, string description, JsonObject properties, params string[] required) => new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
                },
            },
            ["server"] = Server(),
        };

        return new JsonObject
        {
            ["assistant"] = new JsonObject
            {
                ["firstMessage"] = prompt.FirstMessage,
                ["model"] = new JsonObject
                {
                    ["provider"] = options.ModelProvider,
                    ["model"] = options.Model,
                    ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = prompt.SystemPrompt }),
                    ["tools"] = new JsonArray(
                        Tool(IntakeUpdate,
                            "Call after every caller turn about the problem. Returns the single next question to ask, or what to do next.",
                            new JsonObject
                            {
                                ["statement"] = Text("The caller's latest words, as they said them."),
                                ["answers"] = Answers("Answers the caller gave, using question ids from this tool's previous results."),
                                ["tradeHint"] = Text("Optional: the trade the problem seems to belong to."),
                                ["categoryHint"] = Text("Optional: the problem category, if clear."),
                            },
                            "statement"),
                        Tool(CheckAvailability,
                            "Returns up to three available appointment times, each with a slotId. Only after intake_update returned complete with offer_booking.",
                            new JsonObject { ["date"] = Text("Optional preferred date, YYYY-MM-DD.") }),
                        Tool(BookAppointment,
                            "Books one of the times from check_availability. The booking exists only if this tool confirms it.",
                            new JsonObject
                            {
                                ["slotId"] = Text("The slotId of the time the caller chose."),
                                ["name"] = Text("The caller's name."),
                                ["phone"] = Text("Optional callback number; the caller's own number is used if omitted."),
                                ["address"] = Text("The service address, including the postal code."),
                                ["answers"] = Answers("Answers to any booking questions the tools asked for."),
                                ["textConfirmation"] = TextConsent(),
                            },
                            "slotId", "name", "address"),
                        Tool(CaptureLead,
                            "Takes a callback request. The team will call back; never promise when.",
                            new JsonObject
                            {
                                ["name"] = Text("The caller's name."),
                                ["phone"] = Text("Optional callback number; the caller's own number is used if omitted."),
                                ["address"] = Text("Optional service address."),
                                ["textConfirmation"] = TextConsent(),
                            },
                            "name"),
                        // No destination parameter: the backend decides whether and where to transfer (live-transfer X1).
                        Tool(TransferToPerson,
                            "Asks to connect the caller to a person at the business. Only when the caller asks for a person; the backend decides whether that is possible now.",
                            new JsonObject { ["reason"] = Text("Optional: why the caller wants a person, in a few words.") }),
                        new JsonObject { ["type"] = "endCall" }),
                },
                ["serverMessages"] = new JsonArray([.. ServerMessages.Select(m => (JsonNode)m)]),

                // Vapi hangs up when the assistant itself says one of these (documented, checked 2026-11-02), so ending
                // the call does not depend on the model remembering the endCall tool (it did not on a real test call).
                ["endCallPhrases"] = new JsonArray([.. EndCallPhrases.Select(p => (JsonNode)p)]),
                ["artifactPlan"] = new JsonObject { ["recordingEnabled"] = false }, // Vapi records by default
            },
        };
    }

    private static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    /// <summary>caller-confirmations design T3: consent is only ever the caller's yes, never assumed.</summary>
    private static JsonObject TextConsent() => new()
    {
        ["type"] = "boolean",
        ["description"] = "True only if the caller said yes to a text confirmation. Leave out otherwise.",
    };

    private static JsonObject Answers(string description) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["questionId"] = Text("The question id."),
                ["value"] = Text("The answer: an option id for choice questions, 'true' or 'false' for yes/no, otherwise text."),
                ["uncertain"] = new JsonObject { ["type"] = "boolean", ["description"] = "True if the caller was unsure." },
            },
            ["required"] = new JsonArray("questionId", "value"),
        },
    };
}

/// <summary>Header names shared by the webhook and the assistant it renders.</summary>
public static class VapiHeaders
{
    /// <summary>The shared webhook secret (ADR 0005).</summary>
    public const string Secret = "X-Vapi-Secret";
}
