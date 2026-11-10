# Design: Call flow fixes

## Context

See proposal.md (Why). Findings and transcripts are in docs/manual-e2e-test.md, "2026-11-09, task 10.2 run 2". The
relevant code:

- **`CaptureLeadTool`** always calls `LeadCaptureService.CaptureAsync`, which creates a new lead (new id) and links it
  to the conversation (`Conversation.LeadId`). An escalated call with a lead already returns the safety script.
- **`ToolArguments.BookAppointment`:** a `phone` that does not parse is an error ("ask for the callback number
  again"). `LeadCaptureService` treats it the same way (`LeadPhoneNeeded`).
- **`AnswerGrounding`:** a free-text answer is recorded only if it shares a word with the caller's words in that turn.
  On call 0, the caller's "Yes." to "really nothing else?" was rightly not grounding for "No gate code".
- **`IntakeEngine`** classifies the category from the statement (`classifierHints`) but records only answers the
  assistant submits.
- **`IntakeUpdateTool.Format`** gives `ask` results a `say` (`AskGuidance`); `complete` and `slots` results have no
  `say`.
- **`BusinessCalendar.CallAsync`:** a connection whose provider is not registered is marked `ReconnectNeeded`, and
  `CalendarAccessLostException` is thrown.

## Goals / Non-Goals

**Goals:** each finding has a backend fix tested with the real call's sentences; no new tool, no change to what the
assistant is allowed to do.

**Non-Goals:** better prompts alone (the findings show the model does not always follow them); a different model.

## Decisions

### F1. One callback request per call: update, not add

`CaptureLeadTool`, when the conversation already has a lead and the call is not escalated:

- reads that lead;
- merges the new arguments over it (a value given now replaces the old one; one not given is kept);
- re-runs the same validation as a new request (phone normalisation, the category's requirements);
- saves it under the **same id**, and links it again with the latest consent.

The confirmation text and alert records are per call and kind (design N2 of `urgent-lead-notifications`), so a later
consent still sends at most one text.

`LeadCaptureService` gains `UpdateAsync(Lead existing, LeadRequest request, …)` next to `CaptureAsync`, sharing one
private build-and-validate path. The transfer lead (`live-transfer`) is a normal lead, so a callback request after a
transfer attempt updates it. It keeps its "transfer requested" note unless the caller gives one.

*Added during implementation (task 1.2):*
- The lead store writes leads create-only (`attribute_not_exists`), a guard worth keeping. `ILeadStore` gains
  `ReplaceAsync`, which is replace-only (`attribute_exists`), so neither path can do the other's job.
- A callback confirmation skipped for `no_consent` may be taken over by a later pass. Without this, a "yes" given
  with the second piece of the request was never acted on, because the first piece had already recorded "no
  consent" as final. Opted-out and other skips stay final.
- Consent, once given in a call, is kept when a later piece does not repeat it.

*Alternative:* refuse the second call with "already captured". Rejected: on call 2 the second call carried the
number the caller had just spoken, which is better than the caller ID.

### F2. A phone with no digits means "not given"

In `ToolArguments.BookAppointment` and in `LeadCaptureService`, a phone argument without a single digit is treated as
absent, so the caller ID is used, or the caller is asked when there is none. A phone with digits that do not form a
valid number is still refused. A partial number is a real error worth asking about, unlike "this number".

*Alternative:* a list of phrases ("this number", "same number", …). Rejected: callers word it in endless ways, and
"no digits" captures the meaning exactly.

### F3. Open questions: a "no" is complete

`AskGuidance` for `AnswerType.Text`: "If the caller says no, none or nothing, that is a complete answer: submit it as
they said it. Do not ask them to confirm." The grounding check already accepts negatives. This removes the
confirmation loop at its source; the check itself is unchanged.

### F4. Options named in the caller's sentence are recorded

A new pure step, `StatedAnswers.Infer(category, state, statement)`, runs in `IntakeEngine.Apply` after
classification and before the next question is chosen. For each applicable, unanswered `choice` question:

- Each option id is split at `_or_` into alternatives (`wall_or_floor` → `wall` | `floor`), and each alternative into
  words (`under_sink` → `under`, `sink`; `water_heater` → `water`, `heater`).
- An option is **named** if, for one alternative, every word appears in the statement as a whole word, allowing a
  trailing "s".
- If exactly one option is named, and it is not `other`, the answer is recorded as if submitted. An answer the
  assistant submitted in the same turn wins.

Safety screening already runs on the raw statement first, so inference never hides a danger. An inferred answer to a
safety-relevant question goes through the same screen as a submitted one.

*Alternatives:* a prompt rule only. It was already in the prompt ("never ask again for something the caller already
told you") and was not followed on two calls. A fuzzy or AI match was rejected: whole words are predictable and
testable.

*Limits:* only `choice` questions (option ids are known words). Booleans and free text need judgement and stay with
the assistant.

### F5. Next steps in tool results

- `complete` gets `say`, worded by `next`:
  - `offer_booking`: "Call check_availability and offer up to three times."
  - `capture_lead` / `handoff`: "Take their name and callback number, ask whether they would like a text
    confirmation, then call capture_lead once."
- `check_availability`'s `slots` result gets `say`: "When the caller picks a time: get their name, the service
  address with its postal code and the callback number; ask whether they would like a text confirmation; then call
  book_appointment once."

The system prompt keeps its rules; the tool result repeats the one the assistant is about to need.

### F6. Provider not configured: unavailable, not "reconnect needed"

In `BusinessCalendar.CallAsync`, a missing provider throws `CalendarUnavailableException` without saving the
connection. *Changed during implementation (task 3.1):* that exception is sealed, and a message naming the provider
is enough, so no subclass was added. Callers already treat "unavailable" as "offer a
callback". The calendar service logs one error per request: "Calendar provider '{Provider}' is not configured; set
Calendar:Provider={Provider} … bookings are refused until then". The provider name is configuration, not caller data,
so it may be logged. `docs/google-calendar.md` gets a warning in its local section.

## Risks / Trade-offs

- **[F4 infers a wrong option]** → Only exact whole words, exactly one option, never `other`. The answer appears in
  the call's summary as reported by the caller. Tests use the real call sentences and counter-examples ("toilet …
  floor", "under the sink in the kitchen").
- **[F1 merges a mistaken correction]** → The latest stated value wins, which is what the caller just said. The lead
  keeps one id, so the dashboard shows one request.
- **[F2 accepts words the caller meant as a different number]** → Without digits there is no other number to use;
  the assistant is told the caller ID was used (`confirmPhone: true`, as today) and confirms it with the caller.

## Migration Plan

Additive behaviour; no data migration. Existing calls with two leads keep both: only new calls are affected.
