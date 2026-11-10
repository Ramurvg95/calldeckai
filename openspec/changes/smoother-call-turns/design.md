# Design: Smoother call turns

## Context

See proposal.md (Why). The backend builds Vapi's transient assistant per call (`VapiAssistantBuilder`, answer to
`assistant-request`). Today it sets the model, the system prompt, the five function tools, `endCall`,
`endCallPhrases`, `serverMessages` and `artifactPlan`. Everything else is Vapi's default. The end-of-call report is
parsed into `EndOfCallReport` (transcript, times, ended reason) and stored by `ConversationIngestionService`.

All Vapi field names and defaults below were read from Vapi's published OpenAPI schema (`https://api.vapi.ai/api-json`,
downloaded 2026-11-09). Deepgram facts come from developers.deepgram.com/docs/keyterm (checked 2026-11-09).

## Goals / Non-Goals

**Goals:** every voice setting we rely on is explicit, configurable and covered by a builder test; each test call
reports its own latency numbers.

**Non-Goals:** choosing values from guesses. Where a value is a judgement call, the default is Vapi's documented one,
or the value Vapi itself recommends for our symptom. Tuning happens after the owner's next calls, from the
measurements.

## Decisions

### S1. Transcriber: Deepgram Nova-3, US English, endpointing 300 ms, key terms

```json
"transcriber": { "provider": "deepgram", "model": "nova-3", "language": "en-US", "endpointing": 300,
                 "keyterm": ["sparks", "gas", "carbon monoxide", "…"] }
```

- **`endpointing` 300.** Vapi's schema: "Defaults to 10 … 10 can cause some missing transcriptions … This mostly
  happens for one-word utterances. For those uses cases, it's recommended to try 300. It will add a bit of latency but
  the quality and reliability of the experience will be better." One-word answers (names, "yes", "no") are central to
  intake, so 300 ms of extra latency is worth it. It is a setting (`Vapi:Assistant:Transcriber:EndpointingMs`, 10–500).
- **Nova-3**, because Deepgram's keyterm prompting "works with Nova-3 … and Flux" only. Nova-2 has a different,
  weighted `keywords` feature.
- **`language: en-US`.** The pilot businesses are in the US.

*Alternatives:* keep Vapi's default transcriber (we do not know which model it is, and cannot use key terms with it);
Deepgram Flux, which has native turn detection (newer, and changes turn-taking as well, so one variable at a time;
out of scope).

### S2. Key terms: a platform danger-word list plus trade words

- **Danger words.** The safety rules file (`workflows/safety-rules.v1.json`) gains a top-level `keyTerms` array: the
  danger words the rules depend on ("sparks", "sparking", "arcing", "gas", "carbon monoxide", "smoke", "fire",
  "burning smell", "shock", "live wire", "outlet", "breaker panel", …). It lives in the safety file because it is
  platform-owned and safety-relevant, and it is reviewed with the rules (MVP task 3.6).
- **Trade words.** A setting `Vapi:Assistant:Transcriber:ExtraKeyTerms` holds trade words with a default list
  ("water heater", "sump pump", "thermostat", "furnace", …).
- **Validation at load:** at least one term, each 1–40 characters of letters, spaces, hyphens and apostrophes, no
  duplicates (case-insensitive), at most 50 terms in total (Deepgram: "the most important 20-50 terms"; the hard limit
  is "500 tokens per request"). An invalid list stops startup, as an invalid safety file already does.
- **Never from tenant text** (business names, additional instructions) or tool arguments: a key term changes what
  every word on the call is heard as.

*Alternative:* derive terms from the rules' trigger phrases automatically. Rejected: phrases like "smells like gas"
overlap and would exceed the 20–50 guidance, and an automatic list hides what is being boosted.

### S3. Tool messages instead of default fillers

Vapi: "If this message is not provided, one of the default filler messages 'Hold on a sec', 'One moment', …
will be used." Each function tool gets `messages`:

| Tool | `request-start` | `request-response-delayed` |
|---|---|---|
| `intake_update` | empty (see below) | "Thanks, just a moment." after 2,500 ms |
| `check_availability` | "Let me check the schedule." | "Still checking, thanks for waiting." after 2,500 ms |
| `book_appointment` | "Let me book that." | same, after 2,500 ms |
| `capture_lead` | "Let me note that down." (the tool may still ask for a name) | same, after 2,500 ms |
| `transfer_to_person` | "Let me see if someone is available." | same, after 2,500 ms |

`intake_update` runs on almost every turn and our backend answers in about 20–100 ms, so any spoken filler there is
the problem. Whether Vapi accepts an empty `content` (the schema has `maxLength 1000` and no `minLength`) and then
says nothing is **unverified**. Task 2.2 checks it on a recorded call. If Vapi rejects it or still says a filler, the
fallback is a very short acknowledgement ("Okay.").

`blocking` stays false (the default), so the tool call is not delayed by the message. The delays are settings and
must be below the tool budget, which a startup check enforces. *Changed during implementation (task 2.1):* a delay
that is not configured is 5/8 of the tool budget (2,500 ms at the default 4 s, for every tool including
`intake_update`), so a smaller budget never makes the default invalid.

### S4. Silence: a `customer.speech.timeout` hook

```json
"hooks": [{ "on": "customer.speech.timeout",
            "options": { "timeoutSeconds": 7.5, "triggerMaxCount": 2, "triggerResetMode": "onUserSpeech" },
            "do": [{ "type": "say", "exact": "Are you still there?" }] }]
```

Vapi's schema: the clock "starts when the assistant finishes speaking and remains active until the user speaks";
`timeoutSeconds` defaults to 7.5 and `triggerMaxCount` to 3. We use 2 so that a caller who has gone is not prompted
three times. The hook does not end the call: Vapi's own silence handling still ends a dead call (call 2 ended with
`silence-timed-out`).

*Alternative:* a `prompt` action that lets the model rephrase. Rejected: an exact sentence is predictable and cheaper.

### S5. Start-speaking plan: explicit defaults, smart endpointing behind a setting

```json
"startSpeakingPlan": { "waitSeconds": 0.4,
  "transcriptionEndpointingPlan": { "onPunctuationSeconds": 0.1, "onNoPunctuationSeconds": 1.5, "onNumberSeconds": 0.5 } }
```

These are Vapi's documented defaults. Sending them explicitly makes them visible and testable, and lets a test call
change one value at a time. Note that the schema text says `onNumberSeconds` "Defaults to 0.4" while its `@default`
tag says 0.5; we send 0.5. Setting `Vapi:Assistant:SmartEndpointing=livekit` adds
`smartEndpointingPlan: { "provider": "livekit" }` ("We strongly recommend using livekit endpointing when working in
English"). It is off by default so that the first measured call changes only S1–S4.

### S6. Latency from the end-of-call report

The typed report gains `artifact.performanceMetrics` (`turnLatencies[]` with `modelLatency`, `voiceLatency`,
`transcriberLatency`, `endpointingLatency`, `turnLatency`, `unmeasured[]`; and the averages). From the turns, the
backend stores `CallLatency` on the conversation:

- turn count;
- average and maximum `turnLatency`;
- averages of the four components.

A component is averaged only over turns where it was measured. A component listed in `unmeasured`, or 0 when
`turnLatencyUnmeasuredTracked` is absent, is treated as not measured. If no turn measured it, it is null ("unknown"),
not 0. Our recorded fixture reports `modelLatency: 0` and `voiceLatency: 0` on both turns, which is exactly this
case.

Shown in:
- the existing "Stored call …" log line (numbers only);
- the conversation detail API (`latency`);
- a "Call timing" line on the dashboard's call page.

### S7. Prompt rule

The prompt's behaviour rules gain: "If the caller's answer is empty, cut off or does not make sense, ask them to
repeat it. Never guess what they meant." This complements S1 for the case where a word is still lost.

## Risks / Trade-offs

- **[300 ms endpointing adds latency to every turn]** → Vapi recommends it for our symptom; S6 measures the effect, and
  the setting can go back to 10.
- **[Key terms bias recognition]** → A boosted word can be "heard" in similar sounds ("gas" in "glass"). The safety
  screen errs toward escalating, which is the safe direction. The list stays short and reviewed (S2), and the next
  calls check it.
- **[An empty start message may not be supported]** → Fallback "Okay." (S3), decided on a recorded call before the
  owner's test calls.
- **[Nova-3 may cost more than Vapi's default transcriber]** → Measured in the first call's cost breakdown. The owner
  decides if it changes the per-minute estimate.
- **[Field names drift]** → All fields were taken from Vapi's schema on 2026-11-09. Each builder test pins the JSON
  sent, and the first real call after the change confirms Vapi accepts it: an invalid assistant answer is declined
  politely, and the API logs the error.

## Migration Plan

The assistant is built per call, so the change applies from the next call. Rollback: settings restore the previous
behaviour (endpointing 10, no key terms, smart endpointing off); removing the hook and messages needs a code change.

## Open Questions

- Whether smart endpointing (LiveKit) shortens turns for our callers: compare on a later test call with the
  measurements from S6.
