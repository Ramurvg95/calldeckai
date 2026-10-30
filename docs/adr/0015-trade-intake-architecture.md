# ADR 0015: Data-driven trade intake with a deterministic engine

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D15

## Context

Plumbing, HVAC and electrical each need their own problem categories, questions and urgency rules. New trades must be
addable as data, not orchestration code. Question order must be deterministic and testable, and tenants need some
customisation without being able to weaken safety.

## Decision

- **Definitions are versioned JSON files** (`workflows/trades/{trade}.v{n}.json`), checked against a JSON Schema and
  validated at startup: categories, questions (type, options, required, `safetyRelevant`, `when` condition), ordered
  urgency rules, booking policy, lead requirements and summary fields. An invalid definition prevents startup.
- **A declarative condition language**: `all`, `any`, `not`, `eq`, `in`, `answered`, `uncertain`. Data only; no
  code or expressions are executed. `ConditionEvaluator` is a small pure function.
- **`IntakeEngine` (pure, in Domain)**, on each update:
  1. merges submitted answers (a conflicting value returns *clarify*);
  2. runs `SafetyScreen` (ADR 0016), returning *safety* on escalation;
  3. classifies trade and category if unknown, limited to the tenant's enabled offerings (*not offered* otherwise);
  4. selects the first applicable, unanswered question in definition order;
  5. if nothing remains, classifies urgency and returns *complete* with the booking policy's next action.
- **`SummaryBuilder`** produces structured fields and "Customer reports: …; uncertain: …". It never contains a
  diagnosis.
- **Tenant configuration** (`TRADECFG#{trade}`): enabled categories, booking-policy overrides, up to 3 extra
  booking-requirement questions (≤ 200 characters, text or boolean, never safety-relevant), serviced postal codes.
  The merged *effective definition* is rejected if it touches a safety-relevant or platform-required question.
- **Versioning:** a session keeps the definition version it started with.

## Alternatives considered

- **Put every question in the prompt and let the LLM sequence them.** Non-deterministic: questions get skipped or
  repeated, and it cannot be tested.
- **Vapi Workflows.** Business rules would live in Vapi (ADR 0004).
- **One generic question list for all trades.** Explicitly rejected by the owner: the trades need different
  questions and safety follow-ups.
- **Workflows as C# code per trade.** Testable, but every new trade becomes a code change and deployment.

## Consequences

- Each turn costs one tool round trip (warm p95 budget 300 ms). `pending` lets the assistant batch volunteered
  answers; returning two questions per turn is an open question decided from M9 measurements.
- Adding a trade is a new definition file plus definition tests.
