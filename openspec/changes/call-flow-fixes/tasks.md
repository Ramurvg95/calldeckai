# Tasks

Builds on `mvp-first-call-journey`, `caller-confirmations` and `live-transfer`; **archive after
`mvp-first-call-journey`**. Each milestone leaves `dotnet build` (0 warnings) and `dotnet test` green. Tests use the
caller sentences recorded in docs/manual-e2e-test.md (run 2).

## 1. M1: Callback requests and phone numbers

- [ ] 1.1 A phone argument without digits is treated as not given, in `book_appointment` and in lead capture (design
  F2). Verify: unit tests for "This number", "Words without caller ID" and "Wrong digits still refused", including
  the exact phrases from run 2.
- [ ] 1.2 A second `capture_lead` in a call updates the call's request (design F1). Verify: webhook tests for
  "Request given in two pieces", "Consent given on the second call" (one text) and "Escalated call keeps its
  life-safety lead"; a test that a transfer lead is updated and keeps its note.

## 2. M2: Intake answers

- [ ] 2.1 Guidance for free-text questions that a "no" is complete (design F3). Verify: test for "Open question
  guidance".
- [ ] 2.2 Infer a choice answer named in the caller's sentence (design F4). Verify: unit tests for "Location in the
  first sentence" and "Two options named", plus plurals, `a_or_b` options, `other`, an answer submitted in the same
  turn winning, and a safety-relevant inferred answer being screened; a webhook test with run 2's first sentence.
- [ ] 2.3 `say` next steps on `complete` and on `check_availability` times (design F5). Verify: tests for "Times
  offered" and "Callback next".

## 3. M3: Calendar provider

- [ ] 3.1 A connection whose provider is not configured is unavailable, logged, and not marked for reconnection
  (design F6); add the warning to docs/google-calendar.md. Verify: tests for "Fake connection without the fake
  provider" and "Provider configured again".

## 4. M4: Verification

- [ ] 4.1 Run the full quality gate (`dotnet build`, `dotnet test`, `npm run lint`, `npm test`, `npm run build`) and
  record the results. Verify: all pass.
- [ ] 4.2 **Owner and Claude:** repeat run 2's calls 0, 1 and 2; record in docs/manual-e2e-test.md whether each
  finding is gone. Verify: recorded.

## Workflow follow-up

- Next change: the dashboard redesign with an overview page (owner decision 2026-11-10).
