# ADR 0015: Data-driven trade intake workflows

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D15

## Context

Plumbing, HVAC and electrical businesses need different questions, and more trades will follow. The assistant
must ask one question at a time, never repeat a question, follow up based on earlier answers, and produce a
structured summary that separates what the customer reported from any diagnosis. The owner explicitly rejected a
single generic question list.

## Decision

- Each trade is a **versioned JSON definition** (`workflows/trades/{trade}.v{n}.json`), validated against a JSON
  Schema and content rules at startup. A definition holds:
  - categories with their questions;
  - conditional follow-ups, using a small declarative condition language (`all`, `any`, `not`, `eq`, `in`,
    `answered`, `uncertain`);
  - required and optional flags, and urgency rules;
  - lead and booking requirements, the booking policy, and the summary fields.
- A pure **`IntakeEngine`** (in Domain), on each turn:
  - merges answers and flags contradictions;
  - runs the safety screen first;
  - classifies the trade and category within the tenant's enabled offerings;
  - returns exactly one next question, or completion with a next action.
- Tenants can disable categories, override the booking policy and add up to three short booking questions. They
  can never touch safety-relevant or platform-required questions.
- Each call keeps the definition version it started with.

## Alternatives considered

- **Put all questions in the prompt and let the model sequence them.** Non-deterministic: questions get skipped
  or repeated, and it can't be tested offline.
- **Vapi Workflows.** Business rules would live in Vapi rather than our backend.
- **A C# class per trade.** Adding a trade would mean writing and deploying code, and each trade's rules would be
  harder to review.
- **One generic question list.** Rejected by the owner, and a poor experience for callers.

## Consequences

- A new trade is a new definition file plus tests. A `test-trade` fixture proves no engine changes are needed.
- Every branch is unit-testable offline.
- Each turn costs one tool round-trip (target: warm p95 under 300 ms). The `pending` list lets the assistant
  batch answers the caller already volunteered. Latency is measured during the live tests.
