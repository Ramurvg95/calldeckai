# Proposal: Call flow fixes

## Why

The owner's second run of real test calls (2026-11-09, docs/manual-e2e-test.md, "task 10.2 run 2") confirmed that
the safety, voice and notification changes work. It also found six problems, all in how the caller's words reach the
backend:

- Two callback requests were stored in one call, twice. The caller spoke in pieces, and the assistant called
  `capture_lead` after each piece.
- A booking was refused twice as "not a valid phone number". The assistant passed the caller's words ("this number",
  "the number which I call now") as the phone number.
- The gate-code question was asked four times. The assistant asked the caller to confirm a "No gate code", and the
  confirming "Yes." was correctly rejected as not being the answer.
- "Where is the water coming from?" was asked after "I have a leak in my kitchen ceiling", in two calls.
- The last booking was made without asking about a text confirmation.
- A leftover local fake-calendar connection blocked all bookings, and the log did not say why.

The backend answered every tool call in 6–104 ms. Each fix makes the backend handle what callers actually say,
instead of relying on the AI model to follow more prompt rules.

## What Changes

- **One callback request per call.** A second `capture_lead` in the same call updates the call's request (a name, a
  corrected number, consent to a text) instead of creating another one. A life-safety lead stays as it is.
- **"This number" means the caller ID.** A phone argument with no digits at all ("this number", "same one", "the
  number I'm calling from") is treated as not given, so the caller ID is used, as when the phone is left out. Real
  numbers that cannot be parsed still ask the caller again.
- **A "no" is a complete answer to an open question.** The `ask` result for a free-text question tells the assistant
  that "no", "none" or "nothing" is a complete answer, to submit as said and not to ask the caller to confirm.
- **Answers stated in the caller's own sentence are recorded.** For a choice question, if the caller's words in the
  same turn name exactly one of its options ("…leak in my kitchen **ceiling**"), the backend records that option and
  does not ask the question. An option named together with another is not inferred; "other" is never inferred.
- **The text question comes from the tool result.** When `intake_update` returns `complete` and when
  `check_availability` returns times, the result's `say` lists the next steps, including asking about a text
  confirmation. The step then comes in the tool's answer the assistant is acting on, not only in the long system
  prompt.
- **A calendar whose provider is not configured is reported clearly, and no longer damages the connection.**
  - The log names the missing provider and the setting (`Calendar:Provider`).
  - Bookings are still refused in that case: the calendar stays the source of truth.
  - The connection is no longer marked "reconnect needed". Today a configuration mistake changes the stored
    connection, so bookings stay blocked even after the API is restarted correctly. That is how the leftover fake
    connection behaved.
  - `docs/google-calendar.md` warns that a fake connection only works while the API runs with
    `--Calendar:Provider=fake`.

## Capabilities

### New Capabilities

- `caller-input-handling`: how the backend interprets what callers say and what the assistant submits for them, in
  callback requests, phone numbers, open and choice questions, and the steps it gives the assistant, so that a turn
  split in pieces or worded loosely still gives one correct record.

### Modified Capabilities

None in `openspec/specs/` yet. The lead, intake and booking requirements live in the unarchived
`mvp-first-call-journey`; the additions are written into `caller-input-handling`. **Archive after
`mvp-first-call-journey`.**

## Out of scope

- **A faster AI model.** The model is most of each reply (0.9–1.9 s on average); changing it changes cost and
  behaviour and is the owner's decision after these fixes.
- **The dashboard redesign** (planned next, as a separate change).
- **Rewording tenant questions.** The demo tenant's gate-code question stays as configured; the fix is in how its
  answers are handled.
- **Joining speech split by a pause before it reaches the model** (a Vapi turn-taking setting; measured first).
- **Any AWS change.**

## Impact

- **Code:** the `capture_lead` and `book_appointment` tools and their argument parsing, the intake engine (inferring
  stated answers), the `intake_update` and `check_availability` result texts, and the calendar's provider lookup and
  log.
- **Tests:** unit tests with the exact sentences from the real calls, webhook tests for one lead per call, and the
  `ManualCallScriptTests` scripts.
- **Verification on real calls:** confirmed on the owner's next test calls.
- **Cost:** none.
