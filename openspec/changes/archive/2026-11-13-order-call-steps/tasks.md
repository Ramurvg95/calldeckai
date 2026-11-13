# Tasks

Builds on `phone-ordering`; archive that change first. Each task leaves `dotnet build` (0 warnings) and `dotnet
test` green; the web is not touched. No new dependency. Each behaviour's test is shown to fail with the code broken on
purpose, then the code restored.

## 1. The order questions (S1–S4)

- [x] 1.1 Make placing need the three answers (S1, S2, S3): `ToolArguments.TextAnswer` (true, false or missing),
  `callbackConfirmed`, and `PlaceAsync` refusing with `missing_answers`, naming every missing one, after the
  read-back, agreement and name checks. Verify: ordering tool tests for "Placed without asking", "All answered" and
  "Another number given"; each answer missing alone; "asap" still placed with the pickup time rounded as before; a
  text answer of false places with no text; booking text consent unchanged (the caller-confirmations tests pass); the
  existing ordering tests updated to send the answers. Break proofs: each answer's check removed in turn.
- [x] 1.2 Name the questions in `review_order`'s answer and in the `place_order` tool definition (S1, S4): `pickup`
  and `textConfirmation` required, `callbackConfirmed` added, and the restaurant prompt's "Before placing" rule
  reworded to match. Verify: the scenario "Questions named after the read-back" (an ordering tool test), the Vapi
  builder test for the `place_order` schema, and a prompt test for the reworded rule.

## 2. Short menu answers (S5)

- [x] 2.1 Limit `search_menu` to four dishes with `more`, its `say` saying names and prices only, and add the
  prompt's short-answer rule. Verify: the scenario "What biryanis do you have" (an ordering tool test with six
  biryanis: four returned, `more` 2), a prompt test for the rule, and a break proof (the limit removed).

## 3. Whole call, docs and the real call

- [x] 3.1 Update the whole-call script test (the assistant first tries to place without the answers, is told what to
  ask, then places), `docs/phone-ordering.md` (the call steps and the rules table), and run the full gate. Verify:
  the script test passes and fails when the answer check is removed; `dotnet build`, `dotnet test`, the web gate and
  `openspec validate order-call-steps` pass.
  - Recorded 2026-11-13: 1523 .NET tests (0 warnings), lint, 231 Vitest tests, the web build and its secret scan,
    and `openspec validate` pass. Real API run on a scratch table: placing without the answers was refused with
    `missing_answers` [callback, pickup, text]; with them it was placed (E-101, $21.65).
- [x] 3.2 **Owner:** one real order call in which nothing is volunteered: say only the dishes and "yes" to the
  read-back. Verify, recorded here: the assistant asked the callback number, the pickup time and the text before the
  order number; any menu question was answered with at most four dishes.
  - Recorded 2026-11-13 (call E-103, 113 s): "What biryanis do you have?" got four names with prices and an offer of
    more. After the read-back the assistant asked the name, the callback number, the pickup time and a text **in one
    long turn**; the caller answered three, and while starting the fourth the assistant placed the order with
    `textConfirmation` false (the text was not answered: the risk named in design.md). The caller asked for pickup
    "in about an hour": the server stored 9:33 PM, the assistant said 9:30 PM. Tools 13–83 ms; turns 2.0 s average.
    Follow-ups: tasks 4.1 and 4.2.

## 4. From the owner's call (task 3.2)

- [x] 4.1 One question at a time (S6): `review_order`'s answer and the prompt ask the four questions in order, one per
  turn, waiting for each answer; `place_order`'s refusal keeps naming every missing one. Verify: the read-back
  answer's test and a prompt test for the wording; break proofs.
- [x] 4.2 A requested pickup time rounded up to 5 minutes, and said as the server gives it (S7): `PickupTime` rounds
  a time such as 9:33 PM up to 9:35 PM (still checked against opening hours and last orders); the placed answer's
  `say` tells the assistant to say that time exactly. Verify: tests for 9:33 → 9:35, an exact 9:30 kept, rounding past
  the last-order time refused; the owner's next call, recorded here.
  - Recorded 2026-11-13 (call E-104, 166 s, after 4.1 and 4.2): after the read-back the assistant asked the name, the
    callback number, the pickup time and a text **one at a time**, waiting for each answer; the caller's yes to a text
    was sent (the text went out); "as soon as possible" became 10:55 PM and was said as "10:55 PM", as stored. "What
    are the options?" got four dishes with prices and an offer of more. The caller did not ask for an odd time, so the
    9:33 → 9:35 rounding was shown by the tests only. Tools 7–95 ms; turns 2.05 s average.
  - Seen, not fixed here: the callback question was asked twice in a row; the assistant began a menu answer with "I
    don't have the full menu list right now" (untrue); for the mutton biryani, "I need only 1" was taken as the
    "Single" portion without the caller naming it. These are prompt matters for a later change.

## Workflow follow-up

- Archive `phone-ordering` before applying this change, then archive this one after task 3.2.
