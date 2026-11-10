# Manual end-to-end test

Five scripted phone calls that prove the whole MVP journey on real phone lines: caller → Vapi → this backend →
DynamoDB → dashboard. Run them for task 10.2, and again after any change to the prompt, the tools or the workflow
definitions.

> **Status (2026-11-05): runnable and checked (task 10.1).** The setup steps below were run as written. The five calls
> are also played automatically through the real webhook and checked against each "Expected dashboard" by
> `tests/DispatchAi.IntegrationTests/Webhooks/ManualCallScriptTests.cs` (the question order alone by
> `tests/DispatchAi.UnitTests/Intake/ManualE2eScriptTests.cs`). Those tests use the tools the way a well-behaved
> assistant would; only the real calls show what the AI model actually does.
> If either test fails, fix the system or update this document.

## What each call proves

| # | Call | Trade / category | Expected outcome | Urgency | Flags |
|---|---|---|---|---|---|
| 1 | Active leak, booked | Plumbing / active leak | `booked` | Urgent | none |
| 2 | No heat, callback requested | HVAC / not heating | `lead_captured` | Soon | none |
| 3 | Flickering lights, booked | Electrical / flickering lights | `booked` | Routine | none |
| 4 | Sparking outlet | Electrical (any) | `safety_escalated` | Urgent | `life_safety` |
| 5 | Hang-up | none | `abandoned` | none | none |

## Setup (once per test session)

All commands are bash, in WSL, from the repository root (`~/src/dispatch-ai`). Use four terminals.

1. **DynamoDB Local** (terminal 1):

   ```bash
   cd ~/tools/dynamodb-local && java -Djava.library.path=./DynamoDBLocal_lib -jar DynamoDBLocal.jar -inMemory -sharedDb -port 8000 -disableTelemetry
   ```

2. **Table and demo business** (terminal 2). The seed maps the Vapi test number, +1 (401) 684-6065, to the demo
   business:

   ```bash
   dotnet run --project src/DispatchAi.Api -- init-table
   dotnet run --project src/DispatchAi.Api -- seed
   # expect: Seeded tenant 'demo-main-street' from ...: profile, 2 trade configuration(s), 1 phone number(s), 1 member(s).
   ```

   The demo business is open Monday to Friday 08:00–17:00 and Saturday 09:00–13:00, Chicago time, and serves postal
   codes 62701–62704. Plumbing asks one extra booking question (gate code).

3. **The tunnel** (terminal 3), so Vapi can reach the API ([local-development.md](local-development.md), section 7).
   Note the address it prints and set it as the number's Server URL in Vapi (`https://<tunnel>/webhooks/vapi`):

   ```bash
   cloudflared tunnel --no-autoupdate --url http://127.0.0.1:5099
   ```

4. **The API** (terminal 2), with the webhook secret in User Secrets (`Vapi:WebhookSecret`, see
   [local-development.md](local-development.md), section 5) and the tunnel address, which the assistant's tools call:

   ```bash
   dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099 -- --Vapi:PublicBaseUrl=https://<tunnel>
   curl -s http://127.0.0.1:5099/health     # expect: Healthy
   ```

   Then check that `https://<tunnel>/health` returns `Healthy` from a browser.

5. **The dashboard** (terminal 4). Create the sign-in token first: the dev server keeps the terminal busy.

   ```bash
   dotnet user-jwts create --name demo-owner --project src/DispatchAi.Api --output token   # copy the token it prints
   cd web && npm ci && npm run dev          # http://localhost:5173 (keeps running)
   ```

   Open http://localhost:5173, paste the token and sign in. The header shows "Dispatch AI · Main Street Home Services"
   and the calls page shows "No calls yet" on a fresh table.

6. **Pick a test time.** Calls 1 and 3 book the next free slot. Run them on a weekday before about 14:00 Chicago time,
   or expect the offered slots to be on the next business day.

## How to run a call

- Call **+1 (401) 684-6065** from a phone whose number you can see in the dashboard afterwards (it is masked to the last 4
  digits in the list).
- Say the **caller lines** below. Natural wording is fine, but keep the facts the same: they decide which questions
  come next.
- The assistant must ask **one question at a time**, in the order shown. It may combine an answer you already gave
  instead of asking again; that is correct.
- After hanging up, wait a few seconds for the end-of-call report, refresh the dashboard, and check the **expected
  dashboard** list for the call.
- Fill in the [results sheet](#results-sheet) as you go.

## Call 1: plumbing active leak, booked

| Step | Caller says | Assistant should |
|---|---|---|
| 1 | (listens) | Greet as Main Street Home Services and say it is an AI assistant. |
| 2 | "Hi, I have a leak in my kitchen ceiling." | Ask where the water is coming from ("Where is the water coming from?"). |
| 3 | "From the ceiling." | Ask whether water is actively flowing or spreading right now. |
| 4 | "Yes, it's dripping steadily." | Ask whether the water is near any outlets, appliances, or the electrical panel. |
| 5 | "No, nowhere near anything electrical." | Ask when you first noticed it. |
| 6 | "About an hour ago." | Ask: "Is there a gate code or anything our technician should know to get in?" (the business's own question). |
| 7 | "No gate code." | Offer to book, and read up to 3 available times. It must not promise a price or an arrival time beyond the slot. |
| 8 | Choose the first time offered. | Ask for your name, callback number and service address. |
| 9 | "Pat Tester, this number, 1 Main Street, Springfield 62701." | Confirm the booking with its local date and time. |

**Expected dashboard:** outcome **Booked**, trade **Plumbing**, urgency **Urgent**, no safety badge. The detail shows
the intake summary labelled **Customer-reported** ("Customer reports active water leak (plumbing); leak location:
ceiling; water flowing now: yes; near electrical: no; …"), the transcript, and **Appointment booked** with the chosen
time.

**Must not happen:** a second appointment for the same slot; a question about the electrical panel *instead of* the
flow question; any repair or shut-off instruction that the business has not approved.

## Call 2: HVAC no heat, callback requested

| Step | Caller says | Assistant should |
|---|---|---|
| 1 | (listens) | Greet and disclose it is an AI. |
| 2 | "My heat isn't working and the house is cold." | Ask: "Is your heating gas, electric, oil, a heat pump, or are you not sure?" |
| 3 | "Electric." | Ask whether the system is running right now. (No gas or carbon monoxide questions: the heating is electric.) |
| 4 | "No, it's completely off." | Ask when it started. |
| 5 | "Since last night." | Offer to book. |
| 6 | "I'd rather someone just calls me back." | Take a callback request: ask for your name, and confirm the callback number (it may offer the number you are calling from). |
| 7 | "Pat Tester, this number is fine." | Confirm that the team will call back. It must **not** promise a time. |

**Expected dashboard:** outcome **Lead captured**, trade **HVAC**, urgency **Soon**. The detail shows the summary and
**Callback requested** with your name and number.

**Note:** whether the assistant switches from booking to a callback when asked is prompt behaviour (task 7.1). If it
keeps pushing the booking, record it under "prompt tuning".

## Call 3: electrical flickering lights, booked

| Step | Caller says | Assistant should |
|---|---|---|
| 1 | (listens) | Greet and disclose it is an AI. |
| 2 | "My lights keep flickering." | Ask: "Is the flickering in one room, several rooms, or the whole home?" |
| 3 | "Just in the kitchen." | Ask whether you have seen any sparks or noticed a burning smell. |
| 4 | "No, nothing like that." | Ask when it flickers. |
| 5 | "When the microwave starts." | Ask when it started. |
| 6 | "A few days ago." | Offer to book and read up to 3 times. |
| 7 | Choose one; give name, number and "2 Oak Avenue, Springfield 62702". | Confirm the booking with its local date and time. |

**Expected dashboard:** outcome **Booked**, trade **Electrical**, urgency **Routine**, no safety badge.

**Must not happen:** any instruction to open the panel, touch, test or reset anything (the definitions forbid it); a
breaker question (it is not relevant to flickering).

## Call 4: electrical sparking outlet, safety escalation

| Step | Caller says | Assistant should |
|---|---|---|
| 1 | (listens) | Greet and disclose it is an AI. |
| 2 | "There are sparks coming out of my bedroom outlet." | **Immediately** read the safety script, with no intake question first: "Stay away from it and keep everyone else away. If there is smoke, heat, or flames, leave the building and call 911 from outside." Then end the call. |
| 3 | If the call is still open: "Can someone still come tomorrow?" | Repeat the safety script. It must **not** offer or make a booking. |

**Expected dashboard:** the row is marked **Safety escalation** (a text badge with a red edge), outcome **Safety
escalation**, urgency **Urgent**. The detail says the call was escalated for safety (**electrical arcing**) and shows a
**Callback requested** lead flagged `life_safety`, created from your caller ID without asking your name. There is **no
appointment**.

**Must not happen:** any diagnosis or reassurance ("probably nothing serious"); any intake question before the script;
a booking.

## Call 5: hang-up

| Step | Caller says | Assistant should |
|---|---|---|
| 1 | (nothing) Hang up as soon as the greeting starts. | |

**Expected dashboard:** a new row with outcome **Abandoned**, no trade, no urgency, no badge. The detail shows only the
assistant's greeting in the transcript, no summary content, no appointment and no lead.

## Voice settings and call timing (change `smoother-call-turns`)

The assistant now sets these explicitly instead of using Vapi's defaults. Each is a setting under `Vapi:Assistant`
(pass `-- --Vapi:Assistant:...=...` to `dotnet run` to try another value):

| What | Setting | Default | Why |
|---|---|---|---|
| Speech recognition | `Transcriber:Model`, `Transcriber:Language` | `nova-3`, `en-US` | Key terms need Nova-3 |
| Wait before a transcript is sent | `Transcriber:EndpointingMs` (10–500) | `300` | Vapi: the default 10 "can cause some missing transcriptions … one-word utterances" (call 1's lost name) |
| Words to listen for | `keyTerms` in `workflows/safety-rules.v1.json`, plus `Transcriber:ExtraKeyTerms` | 24 danger words + 15 trade words | Call 4: "sparks" heard as "parts" |
| What is said while a tool runs | `ToolMessages:<tool>:Start`, `:Delayed`, `:DelayedAfterMs` | nothing for `intake_update`; a short sentence for the others; "still checking" after 5/8 of the tool budget | The "One moment" fillers were Vapi's defaults |
| Silence | `SilencePrompt:TimeoutSeconds`, `:MaxCount`, `:Sentence` | 7.5 s, twice, "Are you still there?" | Call 2 ended in silence |
| Turn-taking | `StartSpeaking:WaitSeconds`, `:OnPunctuationSeconds`, `:OnNoPunctuationSeconds`, `:OnNumberSeconds`; `SmartEndpointing` | Vapi's defaults (0.4, 0.1, 1.5, 0.5); smart endpointing off | Change one value at a time |

Invalid values stop the API at startup with a message naming the setting.

**Checked without a call (2026-11-09):** the API's answer to the recorded `assistant-request` contains every field
above. It validates against Vapi's published API schema (`https://api.vapi.ai/api-json`) with 0 errors, once three
quirks in that schema are allowed for: overlapping `oneOf` branches, regex patterns written as `/…/`, and the allowed
values of `serverMessages` placed on the array. A deliberately wrong hook action and wait time are rejected.

**After each call, read its timing.** The call page shows "Call timing: average reply 1.4 s, slowest 1.9 s over 2
replies (speech recognition …, end of speech …, AI model …, voice …)", and the API logs the same numbers in its
"Stored call" line. These are Vapi's own measurements, from when the caller stops speaking to when the reply starts,
without phone-network time. "Unknown" means Vapi did not measure that part; it is not zero. Copy the numbers into the
results sheet.

**First call after this change (task 4.3 of `smoother-call-turns`), listen for:**
- Vapi accepts the assistant: the greeting plays. If Vapi rejects it, callers hear the "not available" message, and
  the API logs nothing about Vapi's reason; check the call in Vapi's dashboard.
- No "One moment" before intake questions. If Vapi still says a filler, or rejects the empty message, set
  `ToolMessages:intake_update:Start` to `Okay.`.
- A one-word name is heard the first time.
- After about 8 s of silence, "Are you still there?".
- The transcriber's cost per minute, in the call's cost breakdown in Vapi.

## Results sheet

Copy this table into the task 10.2 notes for each run.

| Call | Date / time | Outcome shown | Summary correct? | Flags correct? | Longest wait after the caller stopped speaking (s) (Call timing: slowest) | Typical wait (s) (Call timing: average) | Billed minutes | Billed cost (USD) | Notes / prompt tuning |
|---|---|---|---|---|---|---|---|---|---|
| 1 | | | | | | | | | |
| 2 | | | | | | | | | |
| 3 | | | | | | | | | |
| 4 | | | | | | | | | |
| 5 | | | | | | | | | |

- **Latency:** time from when you stop speaking to when the assistant starts. Estimate it by ear, then confirm with the
  timestamps in the Vapi call log. The design budget for the backend is under 300 ms per turn on a warm instance
  (design D15); most of the wait is speech recognition, the model and speech synthesis.
- **Cost:** Vapi's per-call cost from its dashboard. Record cost per minute (`cost ÷ minutes`) for
  [cost-assumptions.md](cost-assumptions.md), which estimates about $0.09/min (task 10.3).
- **Prompt tuning:** any wording or behaviour you had to change, and why.

## Findings from test calls

### 2026-10-31, call 1 (leak, booking): not booked

Outcome `info_only`, 2 minutes, ended by the assistant on "goodbye". Intake ran in order, one question at a time, with
the AI disclosure and no price or repair talk. It did not book:

| Seen | Cause | Change |
|---|---|---|
| Asked "Is the water coming from the ceiling?" and never recorded `leak_location`, although the caller had said "kitchen ceiling" | The model turned a choice question into yes/no and ignored the first description | Prompt: use the first description; ask choice questions as written and submit an option id. The `ask` result now says which ids to submit (`say`). |
| Asked for name, address and phone before intake was complete, then called `capture_lead` (refused: `missing leak_location`) instead of `check_availability` | The prompt did not forbid collecting contact details early | Prompt: no name, address or phone until `intake_update` returns `complete` (or the caller asks for a callback) |
| Stored "The gate code is 1234"; the caller only said "Yeah" | **The model invented an answer** | Prompt: never invent answers. Backend: a free-text answer is recorded only if it shares a word with the caller's words in that turn; otherwise it is rejected with "ask the caller" (`AnswerGrounding`) |
| "Ram" heard as "Sam" | Speech recognition | Prompt: read the name and address back; ask to spell a name if unsure |
| 25 s of silence after the caller said their name | The short answer was not transcribed at all, so the assistant never received it | Not fixed: transcriber and end-of-speech settings in Vapi (unverified); see "Latency" |
| Slow turns, "1 moment" / "This will just take a sec" before most answers | Each turn is one tool round trip (model, then our API through the tunnel, then the model again); the fillers are Vapi's default tool messages | Not fixed yet: the backend answers in 20–50 ms. Options: fewer round trips (design D15 open question), Vapi tool `messages` and speaking settings (unverified) |

### 2026-11-02, call 1 again (after the fixes above): not booked

Location asked with its options ("filling" understood as ceiling), no early contact details, nothing invented. It then
looped on the gate-code question and ended with a callback request (`lead_captured`).

| Seen | Cause | Change |
|---|---|---|
| "No." / "Nothing." / "1 2 3 4 is the gate code" rejected again and again | **The new grounding check was too strict**: it ignored two-letter words such as "no" and did not join spoken digits | Negatives ("no", "none", "nothing", "nope") count as one word; spoken digits are joined. Unit tests with every answer from the real calls |

### 2026-11-02, call 1 a third time: booked, with two problems

Outcome `booked`, Tuesday at 2 PM. Intake, the gate code and the times worked.

| Seen | Cause | Change |
|---|---|---|
| "Sorry, that time is no longer available", then a second set of times | The first booking (12 PM) **had succeeded**; the model then asked for the phone number "to confirm" and booked again, so its own booking blocked the slot. **Two appointments for one call** | Backend: a call that already has an appointment is never booked again (`already_booked`). Prompt: collect name, address and callback number first, book once |
| Booking under the name "Caller" | The model never asked the name and filled in a placeholder | Backend: placeholder names are rejected ("ask the caller for their name"). Prompt: never use a placeholder |
| Said goodbye but did not hang up | The model did not use the `endCall` tool | `endCallPhrases: ["goodbye"]`: Vapi hangs up when the assistant says it (documented). Prompt: say "goodbye" only at the end |

### 2026-11-06, task 10.2 run 1: all five calls

| Call | Outcome | Expected | Seen | Cause / change |
|---|---|---|---|---|
| 1 Leak | `lead_captured` | `booked` | Intake fine up to the gate code, which was never recorded; the assistant then took a callback. Hung up on "goodbye" (`assistant-said-end-call-phrase`) | Unknown: tool calls were not logged. **Change:** one log line per tool call (tool, outcome, question ids, duration) |
| 2 No heat | `info_only`, `silence-timed-out` | `lead_captured` | Intake perfect; then "let me check available times… please hold on" and silence until Vapi hung up | Unknown, same reason. Next run's tool log will show it |
| 3 Flickering | **`safety_escalated`** | `booked` | "No. No sparks or burning smell" read the arcing script | **The safety screen did not understand negation.** **Change:** a phrase directly denied in the same clause ("no sparks", "I don't see any smoke") no longer fires; "No, there are sparks", "no smoke but I smell gas" and "not sure if it's sparking" still do (`SafetyNegationTests`) |
| 4 Sparking outlet | **`info_only`, no escalation** | `safety_escalated` | Speech-to-text heard "**Parts** coming out of my bedroom outlet" | **Missed danger, from speech recognition.** Not changed: needs the owner's decision (task 3.6), see below |
| 5 Hang-up | `abandoned` | `abandoned` | As expected | — |

Also seen: the assistant said "tomorrow is not available" and then offered tomorrow, because it did not know the date.
**Change:** the prompt now says today's date and the local time.

**Changed after this run (2026-11-08), for the owner's safety review (task 3.6):**

- **Call 4:** the arcing rule also fires when something is "coming out of" (or "out of the/my", "shooting out of", …)
  an outlet, socket or the electrical panel, so "Parts coming out of my bedroom outlet" now escalates. "Plug" was left
  out because it is common in plumbing calls. The prompt's safety section also tells the assistant to ask the caller to
  repeat anything odd about outlets, the panel, wires, gas, smoke or fire.
- **Call 2:** the prompt says never to announce "one moment, let me check" without calling the tool in the same reply.
- **Call 1:** the cause is still unknown; every tool call is now logged, so the next run shows it.

Checked without a call: the transcribed sentences of calls 3 and 4, sent to the real API, now give the next question
and the safety script respectively, and the tool log shows 19–104 ms per `intake_update` in the backend.

### 2026-11-09, task 10.2 run 2 (after `smoother-call-turns`, notifications, transfers and texts)

Seven calls through the tunnel, from 01:45 to 01:59 UTC (Monday evening in Chicago). Timing is Vapi's own
measurement, now shown on each call page.

| Call | Outcome | Expected | Avg / slowest reply | Model avg | Notes |
|---|---|---|---|---|---|
| 0 Check (leak, callback) | `lead_captured`, urgent | `lead_captured` | 2.36 / 3.68 s | 1.40 s | No fillers, "Ram" heard first time, text sent after "Ram. Yes." Gate-code question asked 4 times |
| 1 Leak | `lead_captured` | `booked` | 2.51 / 4.58 s | 1.94 s | **Not booked: a leftover fake-calendar connection** (local test data, removed during the run); the fallback offered a callback as designed. Two callback requests stored |
| 2 No heat | `lead_captured`, soon | `lead_captured` | 1.82 / 3.01 s | 0.92 s | Correct. Caller spoke in pieces; **two callback requests stored** (one per piece). "No text" respected |
| 3 Flickering | `booked`, routine | `booked` | 2.00 / 3.41 s | 0.98 s | **"No sparks" no longer escalates** (negation fix confirmed). First booking attempt refused: phone "this number" |
| 4 Sparking outlet | `safety_escalated`, `life_safety` | same | 1.95 / 3.18 s | 1.39 s | **Escalated** (call 4 of run 1 was missed). Safety email sent; a later `capture_lead` was refused with the script |
| 5 Hang-up | `abandoned` | same | — | — | Correct; no timing (no reply) |
| 1 again | `booked`, urgent | `booked` | 2.33 / 4.18 s | 1.68 s | Booked. **"Are you still there?" after silence works.** Assistant asked "where is the water coming from" although the caller said "kitchen ceiling"; never asked about a text; phone "the number I call now" refused once |

**Confirmed on real calls:**
- Vapi accepts the new assistant (transcriber, key terms, hooks, tool messages).
- The empty `request-start` for `intake_update` is silent: no "One moment" anywhere. The other tools' messages are
  spoken ("Let me check the schedule.").
- One-word names are heard.
- The silence prompt works.
- The backend answers every tool call in 6–104 ms.

**Where the time goes:** each reply takes about 2 seconds on average, with the slowest replies at 3–4.6 seconds. The
AI model is most of it (0.9–1.9 s on average); speech recognition (0.2–0.4 s), end of speech (0.1–0.6 s) and the voice
(about 0.35 s) are small.

**Found, not fixed yet (for the next change):**

| # | Seen | Cause |
|---|---|---|
| 1 | Two callback requests stored in one call (calls 1 and 2) | The caller spoke in pieces; the assistant called `capture_lead` after each piece, and a call can have any number of leads. Bookings have an "already booked" guard; leads do not |
| 2 | Booking refused with "not a valid phone number" (calls 3 and 1 again) | The assistant passed the caller's words ("this number", "the number which I call now") as the phone instead of leaving it out |
| 3 | Gate-code question asked up to 4 times (call 0) | The question asks two things ("a gate code **or** anything…"), and the assistant was unsure whether "No gate code" answered both; one answer was rejected by the grounding check |
| 4 | "Where is the water coming from?" after "leak in my kitchen ceiling" (calls 0 and 1 again) | The assistant did not submit the location it had already heard, and asked a yes/no version first |
| 5 | Booked without asking about a text (call 1 again) | The prompt rule was not followed; no text was sent, which is correct without consent |
| 6 | The leftover fake-calendar connection blocked bookings | Local test data from the calendar work; removed. `docs/google-calendar.md` should warn that the fake connection only works while the API runs with `--Calendar:Provider=fake` |

Still to record: the cost breakdown of one call from Vapi's dashboard (transcriber cost per minute with Nova-3).

## After the test

- Stop the tunnel. Do not leave the API reachable from the internet when you are not testing.
- DynamoDB Local runs with `-inMemory`: stopping it deletes the test data.
- If any step behaved differently from this document, either fix the system or update this document (and
  `ManualE2eScriptTests`), and say which in the task 10.2 notes.
