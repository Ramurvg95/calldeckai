# Tasks

## 1. Fix

- [x] 1.1 `ClockTime` and `LatestPickup`; the refusal with both limits and the ask-again instruction; the prompt rule.
  Verify: unit tests (24 forms), integration tests for the real call's situation (9 cases) and the updated refusal
  wording, the prompt test; break proofs 5/5 (evening reading, space separator, latest missing, ask-again missing,
  prompt rule); the full .NET gate.

## 2. Deploy

- [ ] 2.1 **AWS (owner-approved):** deploy the pilot. Verify: a test call before or after opening that asks for an
  evening time without "PM" is placed; a refused time is followed by a new place_order in the logs.
  Progress 2026-11-30: deployed (owner-approved, 17 s; function updated 21:26 UTC, /health 200; the published prompt
  has the new rule). Remaining: the test call.
