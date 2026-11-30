using System.Text.Json.Nodes;
using DispatchAi.Application.Assistant;
using DispatchAi.Application.BusinessTypes;
using DispatchAi.Domain.Safety;

namespace DispatchAi.Infrastructure.Telephony.Vapi;

/// <summary>The model the assistant runs on (section <c>Vapi:Assistant</c>).</summary>
public sealed class VapiAssistantOptions
{
    public const string SectionName = "Vapi:Assistant";

    public string ModelProvider { get; set; } = "openai";

    public string Model { get; set; } = "gpt-4o-mini";

    public VapiTranscriberOptions Transcriber { get; set; } = new();

    public VapiSilencePromptOptions SilencePrompt { get; set; } = new();

    public VapiStartSpeakingOptions StartSpeaking { get; set; } = new();

    /// <summary>The platform voice (assistant-voice); no voice id sends none, so Vapi's default voice is used.</summary>
    public VapiVoiceOptions Voice { get; set; } = new();

    /// <summary>
    /// <c>livekit</c> adds Vapi's smart endpointing ("We strongly recommend using livekit endpointing when working in
    /// English"); unset (the default) keeps punctuation-based end-of-turn timing, so one change is measured at a time.
    /// </summary>
    public string? SmartEndpointing { get; set; }

    /// <summary>
    /// What the assistant says while each tool runs (design S3), by tool name. Configured entries replace the defaults
    /// below; every function tool must have one.
    /// </summary>
    public Dictionary<string, VapiToolMessage> ToolMessages { get; set; } = new(StringComparer.Ordinal)
    {
        // Answers in about 20-100 ms on almost every turn: any filler here is what callers heard as "One moment".
        [VapiAssistantBuilder.IntakeUpdate] = new() { Start = "", Delayed = "Thanks, just a moment." },
        [VapiAssistantBuilder.CheckAvailability] = new() { Start = "Let me check the schedule." },
        [VapiAssistantBuilder.BookAppointment] = new() { Start = "Let me book that." },
        [VapiAssistantBuilder.CaptureLead] = new() { Start = "Let me note that down." },
        [VapiAssistantBuilder.TransferToPerson] = new() { Start = "Let me see if someone is available." },

        // Restaurants (phone-ordering): menu and order reads answer in well under a second, so no filler on each item.
        [VapiAssistantBuilder.SearchMenu] = new() { Start = "", Delayed = "Just a moment." },
        [VapiAssistantBuilder.AddItem] = new() { Start = "", Delayed = "Just a moment." },
        [VapiAssistantBuilder.ChangeItem] = new() { Start = "", Delayed = "Just a moment." },
        [VapiAssistantBuilder.RemoveItem] = new() { Start = "", Delayed = "Just a moment." },
        [VapiAssistantBuilder.ReviewOrder] = new() { Start = "", Delayed = "Just a moment." },
        [VapiAssistantBuilder.PlaceOrder] = new() { Start = "Let me place that order." },
        [VapiAssistantBuilder.ChangePickup] = new() { Start = "Let me change that.", Delayed = "Just a moment." },
        [VapiAssistantBuilder.RequestCallback] = new() { Start = "", Delayed = "Just a moment." },
        [VapiAssistantBuilder.OrderStatus] = new() { Start = "Let me look that up.", Delayed = "Just a moment." },
    };
}

/// <summary>
/// The <c>customer.speech.timeout</c> hook (design S4): the clock "starts when the assistant finishes speaking and
/// remains active until the user speaks" (Vapi API reference, checked 2026-11-09).
/// </summary>
public sealed class VapiSilencePromptOptions
{
    /// <summary>Vapi's default is 7.5; Vapi accepts 2 to 1,000.</summary>
    public double TimeoutSeconds { get; set; } = 7.5;

    /// <summary>At most this many prompts per call (Vapi's default is 3; 1-10), counted again after the caller speaks.</summary>
    public int MaxCount { get; set; } = 2;

    public string Sentence { get; set; } = "Are you still there?";
}

/// <summary>
/// <c>startSpeakingPlan</c> (design S5). Defaults are Vapi's documented ones (API reference, checked 2026-11-09), sent
/// explicitly so that they are visible and can be changed one at a time.
/// </summary>
public sealed class VapiStartSpeakingOptions
{
    /// <summary>The minimum wait before the assistant replies, 0-5 s.</summary>
    public double WaitSeconds { get; set; } = 0.4;

    /// <summary>Wait after a transcript ending in punctuation, 0-3 s.</summary>
    public double OnPunctuationSeconds { get; set; } = 0.1;

    /// <summary>Wait after a transcript without final punctuation, 0-3 s.</summary>
    public double OnNoPunctuationSeconds { get; set; } = 1.5;

    /// <summary>Wait after a transcript ending in a number, 0-3 s (the schema text says 0.4, its @default tag 0.5).</summary>
    public double OnNumberSeconds { get; set; } = 0.5;
}

/// <summary>
/// The assistant's <c>voice</c> (assistant-voice), section <c>Vapi:Assistant:Voice</c>. Vapi's own voices only: other
/// providers take other fields. Fields and limits from the Vapi API reference (<c>VapiVoice</c>, checked 2026-11-17).
/// </summary>
public sealed class VapiVoiceOptions
{
    public string Provider { get; set; } = "vapi";

    /// <summary>A built-in Vapi voice name, for example <c>Naina</c>; unset sends no voice.</summary>
    public string? VoiceId { get; set; }

    /// <summary>The Vapi voice generation: <c>1</c>, <c>2</c> or <c>latest</c>. Pinned, so a voice never changes unannounced.</summary>
    public string Version { get; set; } = "2";

    /// <summary>0.25-2; Vapi's default is 1.</summary>
    public double Speed { get; set; } = 1;

    public static readonly IReadOnlyList<string> Versions = ["1", "2", "latest"];
}

/// <summary>
/// A tool's <c>request-start</c> and <c>request-response-delayed</c> messages (Vapi API reference, checked 2026-11-09:
/// without a <c>request-start</c> message Vapi says one of its default fillers, "Hold on a sec", "One moment", …).
/// </summary>
public sealed class VapiToolMessage
{
    /// <summary>Said when the tool starts; empty means nothing (whether Vapi then stays silent is checked in task 4.3).</summary>
    public string Start { get; set; } = "";

    /// <summary>Said only if the tool has not answered after <see cref="DelayedAfterMs"/>.</summary>
    public string Delayed { get; set; } = "Still checking, thanks for waiting.";

    /// <summary>
    /// Must be below the tool budget (<c>Vapi:ToolBudgetMilliseconds</c>), or the fallback comes first. Unset: 5/8 of
    /// the budget (2,500 ms at the default 4 s), filled in at startup by <see cref="VapiVoiceSettings.ApplyBudget"/>.
    /// </summary>
    public int? DelayedAfterMs { get; set; }

    /// <summary>The delay used when none is configured.</summary>
    public static int DefaultDelay(int toolBudgetMilliseconds) => toolBudgetMilliseconds * 5 / 8;
}

/// <summary>
/// Speech recognition (smoother-call-turns design S1), section <c>Vapi:Assistant:Transcriber</c>. Field names and the
/// endpointing guidance are from Vapi's API reference (checked 2026-11-09).
/// </summary>
public sealed class VapiTranscriberOptions
{
    /// <summary>Key-term prompting needs Nova-3 or Flux (developers.deepgram.com/docs/keyterm).</summary>
    public string Model { get; set; } = "nova-3";

    public string Language { get; set; } = "en-US";

    /// <summary>
    /// Silence before a transcript is sent, 10–500 ms. Vapi's default of 10 "can cause some missing transcriptions …
    /// mostly … one-word utterances … it's recommended to try 300".
    /// </summary>
    public int EndpointingMs { get; set; } = 300;

    /// <summary>Trade words added to the safety rules' danger words; null means <see cref="DefaultExtraKeyTerms"/>.</summary>
    public string[]? ExtraKeyTerms { get; set; }

    public static readonly IReadOnlyList<string> DefaultExtraKeyTerms =
    [
        "water heater", "sump pump", "garbage disposal", "shut-off valve", "sewer line", "backflow",
        "thermostat", "furnace", "boiler", "heat pump", "air handler", "condenser",
        "circuit breaker", "GFCI", "dimmer switch",
    ];
}

/// <summary>
/// The key terms every assistant sends (design S2): the safety rules' danger words, then the configured trade words,
/// de-duplicated. Built and validated once at startup; never from tenant text or tool arguments.
/// </summary>
public sealed record VapiKeyTerms(IReadOnlyList<string> Terms)
{
    public const int MinEndpointingMs = 10;
    public const int MaxEndpointingMs = 500;

    /// <exception cref="InvalidOperationException">The terms or the endpointing setting are invalid; startup stops.</exception>
    public static VapiKeyTerms Create(SafetyRuleSet safetyRules, VapiTranscriberOptions transcriber)
    {
        ArgumentNullException.ThrowIfNull(safetyRules);
        ArgumentNullException.ThrowIfNull(transcriber);
        var extra = transcriber.ExtraKeyTerms ?? [.. VapiTranscriberOptions.DefaultExtraKeyTerms];
        var problems = SafetyRuleSetValidator.KeyTermProblems(extra, "Vapi:Assistant:Transcriber:ExtraKeyTerms", required: false).ToList();
        var terms = safetyRules.KeyTerms.Concat(extra.Where(t => t is not null)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (terms.Count > SafetyRuleSetValidator.MaxKeyTerms)
        {
            problems.Add($"The safety key terms and Vapi:Assistant:Transcriber:ExtraKeyTerms make {terms.Count} key terms; at most {SafetyRuleSetValidator.MaxKeyTerms} are allowed.");
        }

        if (transcriber.EndpointingMs is < MinEndpointingMs or > MaxEndpointingMs)
        {
            problems.Add($"Vapi:Assistant:Transcriber:EndpointingMs must be {MinEndpointingMs}-{MaxEndpointingMs} (was {transcriber.EndpointingMs}).");
        }

        return problems.Count > 0
            ? throw new InvalidOperationException("Invalid voice settings:" + Environment.NewLine + string.Join(Environment.NewLine, problems.Select(p => "  - " + p)))
            : new VapiKeyTerms(terms);
    }
}

/// <summary>Startup checks of the voice settings that are not about key terms (design S3).</summary>
public static class VapiVoiceSettings
{
    /// <summary>Fills each unset delayed-message time from the tool budget.</summary>
    public static void ApplyBudget(VapiAssistantOptions options, int toolBudgetMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var message in options.ToolMessages.Values.Where(m => m is not null && m.DelayedAfterMs is null))
        {
            message.DelayedAfterMs = VapiToolMessage.DefaultDelay(toolBudgetMilliseconds);
        }
    }

    /// <param name="toolBudgetMilliseconds">The webhook's per-tool budget (<c>Vapi:ToolBudgetMilliseconds</c>).</param>
    /// <exception cref="InvalidOperationException">A setting is invalid; startup stops.</exception>
    public static void Validate(VapiAssistantOptions options, int toolBudgetMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(options);
        var problems = new List<string>();
        foreach (var tool in VapiAssistantBuilder.FunctionTools)
        {
            if (!options.ToolMessages.TryGetValue(tool, out var message) || message is null)
            {
                problems.Add($"Vapi:Assistant:ToolMessages:{tool} is missing.");
                continue;
            }

            var delay = message.DelayedAfterMs ?? VapiToolMessage.DefaultDelay(toolBudgetMilliseconds);
            if (delay < 100 || delay >= toolBudgetMilliseconds)
            {
                problems.Add($"Vapi:Assistant:ToolMessages:{tool}:DelayedAfterMs must be at least 100 and below the tool budget of {toolBudgetMilliseconds} ms (was {delay}).");
            }

            if (string.IsNullOrWhiteSpace(message.Delayed) || message.Delayed.Length > 200 || (message.Start?.Length ?? 0) > 200)
            {
                problems.Add($"Vapi:Assistant:ToolMessages:{tool} needs a delayed message, and both messages must be at most 200 characters.");
            }
        }

        var silence = options.SilencePrompt;
        if (silence.TimeoutSeconds is < 2 or > 1000 || silence.MaxCount is < 1 or > 10 || string.IsNullOrWhiteSpace(silence.Sentence) || silence.Sentence.Length > 200)
        {
            problems.Add("Vapi:Assistant:SilencePrompt needs TimeoutSeconds 2-1000, MaxCount 1-10 and a sentence of at most 200 characters.");
        }

        var start = options.StartSpeaking;
        if (start.WaitSeconds is < 0 or > 5 || new[] { start.OnPunctuationSeconds, start.OnNoPunctuationSeconds, start.OnNumberSeconds }.Any(s => s is < 0 or > 3))
        {
            problems.Add("Vapi:Assistant:StartSpeaking needs WaitSeconds 0-5 and the end-of-turn timings 0-3.");
        }

        if (options.Voice is { VoiceId: var voiceId } voice && (voiceId is not null || voice.Provider != "vapi"))
        {
            if (voice.Provider != "vapi")
            {
                problems.Add($"Vapi:Assistant:Voice:Provider must be 'vapi'; only Vapi's own voices are supported (was '{voice.Provider}').");
            }
            else if (string.IsNullOrWhiteSpace(voiceId) || voiceId.Length > 100)
            {
                problems.Add("Vapi:Assistant:Voice:VoiceId must name a Vapi voice, for example 'Naina' (at most 100 characters).");
            }

            if (!VapiVoiceOptions.Versions.Contains(voice.Version))
            {
                problems.Add($"Vapi:Assistant:Voice:Version must be 1, 2 or latest (was '{voice.Version}').");
            }

            if (voice.Speed is < 0.25 or > 2)
            {
                problems.Add($"Vapi:Assistant:Voice:Speed must be 0.25-2 (was {voice.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}).");
            }
        }

        if (options.SmartEndpointing is { Length: > 0 } smart && smart != "livekit")
        {
            problems.Add($"Vapi:Assistant:SmartEndpointing must be 'livekit' or unset (was '{smart}').");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Invalid voice settings:" + Environment.NewLine + string.Join(Environment.NewLine, problems.Select(p => "  - " + p)));
        }
    }
}

/// <summary>
/// Renders an <see cref="AssistantPrompt"/> as Vapi's transient assistant, the answer to <c>assistant-request</c>
/// (design D4; shape confirmed on real calls, design D2).
/// </summary>
public static class VapiAssistantBuilder
{
    public const string IntakeUpdate = AssistantTools.IntakeUpdate;
    public const string CheckAvailability = AssistantTools.CheckAvailability;
    public const string BookAppointment = AssistantTools.BookAppointment;
    public const string CaptureLead = AssistantTools.CaptureLead;
    public const string TransferToPerson = AssistantTools.TransferToPerson;
    public const string SearchMenu = AssistantTools.SearchMenu;
    public const string AddItem = AssistantTools.AddItem;
    public const string ChangeItem = AssistantTools.ChangeItem;
    public const string RemoveItem = AssistantTools.RemoveItem;
    public const string ReviewOrder = AssistantTools.ReviewOrder;
    public const string PlaceOrder = AssistantTools.PlaceOrder;
    public const string RequestCallback = AssistantTools.RequestCallback;
    public const string OrderStatus = AssistantTools.OrderStatus;
    public const string ChangePickup = AssistantTools.ChangePickup;

    /// <summary>The webhook's default per-tool budget (<c>VapiWebhookOptions.ToolBudgetMilliseconds</c>).</summary>
    public const int DefaultToolBudgetMilliseconds = 4000;

    /// <summary>The function tools, in the order they are sent.</summary>
    public static readonly IReadOnlyList<string> FunctionTools =
        [IntakeUpdate, CheckAvailability, BookAppointment, CaptureLead, TransferToPerson, SearchMenu, AddItem, ChangeItem, RemoveItem, ReviewOrder, PlaceOrder, RequestCallback, OrderStatus, ChangePickup];

    /// <summary>
    /// The only server messages the assistant subscribes to (design D2: Vapi honours the list; without it every turn
    /// sends speech and conversation updates). <c>assistant-request</c> is sent regardless, from the phone number.
    /// </summary>
    public static readonly IReadOnlyList<string> ServerMessages = ["tool-calls", "end-of-call-report"];

    /// <summary>Said by the assistant only at the end of a call (the prompt tells it so); Vapi then hangs up.</summary>
    public static readonly IReadOnlyList<string> EndCallPhrases = ["goodbye"];

    /// <summary>
    /// Keeps the function tools the business type offers, and every tool that is not ours (Vapi's own <c>endCall</c>).
    /// </summary>
    private static JsonArray Only(IReadOnlySet<string>? offered, JsonArray all)
    {
        if (offered is null)
        {
            return all;
        }

        for (var i = all.Count - 1; i >= 0; i--)
        {
            if (all[i]?["function"]?["name"]?.GetValue<string>() is { } name && !offered.Contains(name))
            {
                all.RemoveAt(i);
            }
        }

        return all;
    }

    /// <param name="toolServerUrl">Absolute URL of this backend's webhook, which every tool calls.</param>
    /// <param name="webhookSecret">
    /// Sent in each tool's <c>server.headers</c>: Vapi attaches the org credential only to URLs from saved configuration
    /// (design D4). Vapi echoes it back in later payloads, so raw bodies are never logged or stored (design D2).
    /// </param>
    /// <param name="keyTerms">The validated platform key terms (smoother-call-turns design S2).</param>
    /// <param name="tools">The tools the business's type offers (business-types design B3); null sends every tool.</param>
    public static JsonObject Build(
        AssistantPrompt prompt, VapiAssistantOptions options, string toolServerUrl, string webhookSecret, VapiKeyTerms keyTerms, IReadOnlySet<string>? tools = null)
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
            ["messages"] = Messages(options.ToolMessages[name]),
        };

        var assistant = new JsonObject
        {
            ["firstMessage"] = prompt.FirstMessage,
            ["transcriber"] = new JsonObject
            {
                ["provider"] = "deepgram",
                ["model"] = options.Transcriber.Model,
                ["language"] = options.Transcriber.Language,
                ["endpointing"] = options.Transcriber.EndpointingMs,
                ["keyterm"] = new JsonArray([.. keyTerms.Terms.Select(t => (JsonNode)t)]),
            },
            ["model"] = new JsonObject
            {
                ["provider"] = options.ModelProvider,
                ["model"] = options.Model,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = prompt.SystemPrompt }),
                ["tools"] = Only(tools, new JsonArray(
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

                    // Restaurants (phone-ordering design P3): the server matches names and prices everything.
                    Tool(SearchMenu,
                        "Finds dishes on the menu by name or category, with prices, choices and whether sold out today.",
                        new JsonObject { ["query"] = Text("What the caller asked about, such as 'biryani' or 'desserts'.") },
                        "query"),
                    Tool(AddItem,
                        "Adds a dish to the order. Answers 'ask' when a required choice is missing; then call again with it.",
                        new JsonObject
                        {
                            ["item"] = Text("The dish as the caller named it."),
                            ["quantity"] = new JsonObject { ["type"] = "integer", ["description"] = "How many; 1 if not said." },
                            ["choices"] = Names("The choices the caller said, such as 'large' or 'extra spicy'."),
                            ["note"] = Text("Optional: a note for the kitchen, such as 'no onions' or an allergy."),
                        },
                        "item"),
                    Tool(ChangeItem,
                        "Changes a line of the order: its quantity, its choices or its note.",
                        new JsonObject
                        {
                            ["line"] = Text("The line id, such as L1, from the last answer."),
                            ["quantity"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional: the new quantity." },
                            ["choices"] = Names("Optional: all the choices the line should now have."),
                            ["note"] = Text("Optional: the new note."),
                        },
                        "line"),
                    Tool(RemoveItem,
                        "Removes a line from the order.",
                        new JsonObject { ["line"] = Text("The line id, such as L1, from the last answer.") },
                        "line"),
                    Tool(ReviewOrder,
                        "Returns the whole order with its total, as readBack, to read to the caller word for word before placing it.",
                        new JsonObject()),
                    Tool(PlaceOrder,
                        "Places the order once the caller agreed to the read-back. The order exists only if this answers 'placed'.",
                        new JsonObject
                        {
                            ["name"] = Text("The name for the order."),
                            ["callbackConfirmed"] = new JsonObject { ["type"] = "boolean", ["description"] = "True only if the caller said the number they are calling from is the best callback number." },
                            ["phone"] = Text("The callback number the caller gave, if not the number they are calling from."),
                            ["pickup"] = Text("When the caller said they will pick it up: 'asap', minutes from now such as 'in 30 minutes', or a time today such as '6:40 PM'. If what they said is unclear (\"1 30\"), ask before calling."),
                            ["callerAgreed"] = new JsonObject { ["type"] = "boolean", ["description"] = "True only if the caller said yes to the read-back." },
                            // order-call-steps S1: the caller's answer either way; never left out.
                            ["textConfirmation"] = new JsonObject { ["type"] = "boolean", ["description"] = "The caller's answer to a text confirmation: true for yes, false for no." },
                        },
                        "name", "pickup", "callerAgreed", "textConfirmation"),
                    // kitchen-callbacks: staff call back for what only they can do; a caller asks about their own order.
                    Tool(RequestCallback,
                        "Asks the kitchen to call the caller back: to change or cancel an order already placed, or for anything only staff can do. The kitchen calls the number the caller is calling from.",
                        new JsonObject
                        {
                            ["reason"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("change_order", "cancel_order", "other"), ["description"] = "Why staff should call." },
                            ["note"] = Text("What the caller wants, in a few words, for example 'add one garlic naan to C-104'."),
                            ["orderNumber"] = Text("Optional: the order number the caller gave, such as C-104."),
                        },
                        "reason", "note"),
                    Tool(OrderStatus,
                        "Returns today's orders placed from or for the number the caller is calling from: number, status and pickup time.",
                        new JsonObject()),
                    // pickup-change: the caller changes the time of the order placed on this call.
                    Tool(ChangePickup,
                        "Changes the pickup time of the order placed on this call, if the kitchen has not started it. The time changes only if this answers 'changed'.",
                        new JsonObject
                        {
                            ["pickup"] = Text("The new time the caller asked for: 'asap', minutes from now such as 'in 30 minutes', or a time today such as '7 PM'."),
                        },
                        "pickup"),
                    new JsonObject { ["type"] = "endCall" })),
            },
            ["serverMessages"] = new JsonArray([.. ServerMessages.Select(m => (JsonNode)m)]),
            ["startSpeakingPlan"] = StartSpeakingPlan(options),

            // Instead of silence that ends in a hang-up (design S4).
            ["hooks"] = new JsonArray(new JsonObject
            {
                ["on"] = "customer.speech.timeout",
                ["options"] = new JsonObject
                {
                    ["timeoutSeconds"] = options.SilencePrompt.TimeoutSeconds,
                    ["triggerMaxCount"] = options.SilencePrompt.MaxCount,
                    ["triggerResetMode"] = "onUserSpeech",
                },
                ["do"] = new JsonArray(new JsonObject { ["type"] = "say", ["exact"] = options.SilencePrompt.Sentence }),
            }),

            // Vapi hangs up when the assistant itself says one of these (documented, checked 2026-11-02), so ending
            // the call does not depend on the model remembering the endCall tool (it did not on a real test call).
            ["endCallPhrases"] = new JsonArray([.. EndCallPhrases.Select(p => (JsonNode)p)]),
            ["artifactPlan"] = new JsonObject { ["recordingEnabled"] = false }, // Vapi records by default
        };

        // assistant-voice: the platform voice. A business's own voice, when added, takes precedence here.
        if (options.Voice is { VoiceId: { Length: > 0 } voiceId } voice)
        {
            assistant["voice"] = new JsonObject
            {
                ["provider"] = voice.Provider,
                ["voiceId"] = voiceId,
                ["version"] = voice.Version,
                ["speed"] = voice.Speed,
            };
        }

        return new JsonObject { ["assistant"] = assistant };
    }

    private static JsonObject StartSpeakingPlan(VapiAssistantOptions options)
    {
        var plan = new JsonObject
        {
            ["waitSeconds"] = options.StartSpeaking.WaitSeconds,
            ["transcriptionEndpointingPlan"] = new JsonObject
            {
                ["onPunctuationSeconds"] = options.StartSpeaking.OnPunctuationSeconds,
                ["onNoPunctuationSeconds"] = options.StartSpeaking.OnNoPunctuationSeconds,
                ["onNumberSeconds"] = options.StartSpeaking.OnNumberSeconds,
            },
        };
        if (options.SmartEndpointing is { Length: > 0 } provider)
        {
            plan["smartEndpointingPlan"] = new JsonObject { ["provider"] = provider };
        }

        return plan;
    }

    /// <summary>
    /// <c>blocking</c> stays false (Vapi's default), so the tool call is never held back by the message (design S3).
    /// </summary>
    private static JsonArray Messages(VapiToolMessage message) =>
    [
        new JsonObject { ["type"] = "request-start", ["content"] = message.Start ?? "" },
        new JsonObject
        {
            ["type"] = "request-response-delayed",
            ["content"] = message.Delayed,
            ["timingMilliseconds"] = message.DelayedAfterMs ?? VapiToolMessage.DefaultDelay(DefaultToolBudgetMilliseconds),
        },
    ];

    private static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Names(string description) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = new JsonObject { ["type"] = "string" },
    };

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
