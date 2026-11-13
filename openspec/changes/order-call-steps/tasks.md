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
- [ ] 3.2 **Owner:** one real order call in which nothing is volunteered: say only the dishes and "yes" to the
  read-back. Verify, recorded here: the assistant asked the callback number, the pickup time and the text before the
  order number; any menu question was answered with at most four dishes.

## Workflow follow-up

- Archive `phone-ordering` before applying this change, then archive this one after task 3.2.
