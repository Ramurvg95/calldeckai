# Tasks

Builds on `mvp-first-call-journey` (and the tools added by `live-transfer`); **archive after
`mvp-first-call-journey`**. Each milestone leaves `dotnet build` (0 warnings) and `dotnet test` green. No test calls
Vapi or Deepgram.

## 1. M1: Transcriber and key terms

- [x] 1.1 Add `keyTerms` to the safety rules file and its JSON schema, loaded and validated with the rules (design S2:
  1–40 characters of letters, spaces, hyphens and apostrophes, no duplicates). Verify: loader tests for a valid list,
  each invalid case, and the shipped file (contains "sparks", "gas", "carbon monoxide").
- [x] 1.2 Add the transcriber settings (`Vapi:Assistant:Transcriber`: model, language, endpointing 10–500, extra key
  terms) and emit `transcriber` (design S1). Key terms are the safety list plus the extra terms, de-duplicated, at most
  50, never from tenant text. Verify: builder tests for spec scenarios "Assistant asks for reliable one-word
  transcription", "Danger words are key terms" and "Tenant text never becomes a key term"; a startup test that more
  than 50 terms, or an endpointing value out of range, stops startup.

## 2. M2: What the caller hears

- [x] 2.1 Add per-tool `messages` (design S3): a `request-start` and a `request-response-delayed` for every function
  tool, with configurable texts and delays, and a startup check that every delay is below the tool budget. Verify:
  builder tests for "No default filler" and "Slow tool is not silent"; a startup test for a delay at or above the
  budget.
- [x] 2.2 Add the `customer.speech.timeout` hook (design S4) with configurable timeout, count and sentence. Verify:
  builder test for "Silence prompt configured".
- [x] 2.3 Add the explicit `startSpeakingPlan` with Vapi's documented defaults, and `smartEndpointingPlan` when
  `Vapi:Assistant:SmartEndpointing=livekit` (design S5). Verify: builder tests for "Defaults sent explicitly" and the
  setting on and off.
- [x] 2.4 Add the prompt rule for an empty or cut-off answer (design S7). Verify: prompt test for "Prompt rule
  present".

## 3. M3: Measuring turns

- [x] 3.1 Parse `artifact.performanceMetrics` in the end-of-call report and compute the call's latency (design S6:
  turn count, average and slowest turn, component averages over measured turns only). Verify: contract test over the
  recorded fixture (2 turns, average 1,418 ms, slowest 1,892 ms, model and voice unknown); unit tests for `unmeasured`
  lists and for a report without metrics.
- [x] 3.2 Store the latency on the conversation and add it to the "Stored call" log line. Verify: ingestion tests
  for "Metrics stored from the report" and "Report without metrics"; a log-capture test (numbers only).
- [x] 3.3 Show it in the detail API (`latency`) and as "Call timing" on the call page. Verify: API and Vitest tests,
  including "Unmeasured latency is not zero"; `npm run lint`, `npm run build`.

## 4. M4: Documentation and verification

- [x] 4.1 Document the settings and how to read a call's timing in docs/manual-e2e-test.md and
  docs/local-development.md, and add the transcriber row to docs/cost-assumptions.md as unverified. Verify: the
  documented local steps run as written (the assistant JSON from a local `assistant-request` shows every new field).
- [x] 4.2 Run the full quality gate (`dotnet build`, `dotnet test`, `npm run lint`, `npm test`, `npm run build`) and
  record the results. Verify: all pass.
- [ ] 4.3 **Owner and Claude:** one real test call before the task 10.2 run. Check that Vapi accepts the assistant,
  whether an empty `request-start` stays silent (otherwise switch `intake_update` to "Okay." per design S3), that a
  one-word name is heard, and that "Are you still there?" comes after silence. Record the call's timing and the
  transcriber's cost per minute. Verify: recorded in docs/manual-e2e-test.md, and the open settings decided.

## Workflow follow-up

- Compare smart endpointing (LiveKit) on a later test call, using the call timing numbers (design, Open Questions).
- Archive after `mvp-first-call-journey`.
