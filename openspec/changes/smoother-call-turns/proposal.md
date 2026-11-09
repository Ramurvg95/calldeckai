# Proposal: Smoother call turns

## Why

The owner's real test calls (docs/manual-e2e-test.md, 2026-10-31 to 2026-11-06) found problems that do not come from
our backend, which answers each tool call in 19–104 ms. They come from how the Vapi assistant is configured, which
today is Vapi's defaults for everything except the model and the tools:

- **A short answer was never heard.** After the caller said their name ("Ram"), there were 25 s of silence: the word
  was not transcribed, so the assistant never got it. Vapi's API reference (checked 2026-11-09) says the default
  Deepgram `endpointing` of 10 ms "can cause some missing transcriptions … This mostly happens for one-word
  utterances … it's recommended to try 300".
- **A danger word was misheard.** "Sparks coming out of my outlet" was transcribed as "Parts …" on call 4, and the
  call was not escalated. The backend now catches this phrase. But speech recognition can be told which words matter:
  Deepgram's `keyterm` "allows you improve Keyword Recall Rate … up to 90%".
- **"One moment" before almost every answer.** These fillers are Vapi's default tool messages: "If this message is not
  provided, one of the default filler messages 'Hold on a sec', 'One moment', 'Just a sec', 'Give me a moment' or
  'This'll just take a sec' will be used."
- **Long silences end in a hang-up.** When nothing is heard, the assistant waits and then Vapi ends the call
  (`silence-timed-out` on call 2). Vapi's `customer.speech.timeout` hook can say something instead.
- **No numbers for latency.** Latency is estimated by ear. Vapi's end-of-call report already carries
  `artifact.performanceMetrics`, with per-turn latency (our recorded test call: average turn 1,418 ms), but we ignore
  it.

## What Changes

- **Transcriber.** The assistant sets Deepgram explicitly: model, US English, `endpointing` 300 ms, and a list of key
  terms. The key terms are the safety rules' danger words (sparks, gas, carbon monoxide, smoke, …) plus trade
  words (breaker, outlet, water heater, …). All of these are configurable; the key terms come from the platform's
  safety rules and trade definitions, not from tenants.
- **Tool messages.** Each tool gets its own short `request-start` message instead of Vapi's default fillers. For
  `intake_update`, which runs on almost every turn, this is a plain acknowledgement, or nothing at all if Vapi accepts
  an empty message (checked during implementation). Each tool also gets a `request-response-delayed` message after a
  configurable time ("Still checking, thanks for waiting"), so a slow tool is never silent.
- **Silence.** A `customer.speech.timeout` hook asks "Are you still there?" after a configurable silence (default
  7.5 s), at most twice. This replaces a silent wait that ends in a hang-up.
- **Start-speaking timing.** Vapi's `startSpeakingPlan` (wait time, punctuation-based end-of-turn) becomes
  configurable, with Vapi's documented defaults unless measurements say otherwise. Smart endpointing (LiveKit) is
  available behind a setting, off by default, until a test call compares it.
- **Measurement.** The end-of-call report's latency averages are stored on the call: average and slowest turn,
  transcriber, endpointing, model and voice latency, and turn count. They appear in the call's log line and on the
  dashboard's call page, so each test call shows its own numbers.
- **Prompt.** One rule: if the caller's answer seems cut off or empty, ask them to repeat it instead of moving on.

## Capabilities

### New Capabilities

- `voice-call-quality`: how the assistant listens and speaks on a call (transcription, turn-taking, what it says
  while a tool runs and when the caller is silent) and how each call's turn latency is measured and shown.

### Modified Capabilities

None in `openspec/specs/` yet. The assistant definition lives in the unarchived `mvp-first-call-journey`; the
additions are written into `voice-call-quality`. **Archive after `mvp-first-call-journey`.**

## Out of scope

- **Changing the AI model, the voice, or the voice provider.** These change cost and sound, and are the owner's choice
  after measurements.
- **Fewer tool round trips per turn**, for example asking two questions at once (design D15's open question). This
  waits for the measurements this change adds.
- **Deepgram Flux or other transcriber providers.**
- **Recording calls**, which stays off.
- **Per-tenant tuning of any of these settings.** They are platform settings.
- **Any AWS change.**

## Impact

- **Code:** the Vapi assistant builder (transcriber, hooks, tool messages, start-speaking plan), its options, the
  prompt template, the end-of-call message type (performance metrics), the conversation record and its detail API,
  and the dashboard call page.
- **Tests:** assistant builder tests (the exact JSON sent to Vapi), ingestion tests with the recorded end-of-call
  fixture, API and Vitest tests. No test calls Vapi.
- **Verification on real calls:** the improvement itself (fewer missed words, faster turns) can only be confirmed on
  the owner's next test calls (MVP task 10.2), now with measured numbers.
- **Cost:** no new service. Vapi passes provider costs through per minute. Whether the chosen Deepgram model costs
  more than Vapi's default transcriber is **unverified**: it is checked in the first test call's cost breakdown (the
  transcriber was $0.014 of an 83-second call, 2026-11-06).
