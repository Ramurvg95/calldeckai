# ADR 0013: Testing strategy

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D13

## Context

Core business rules must be testable offline, and no automated test may depend on paid external APIs (Vapi, AWS).
Booking correctness and tenant isolation need tests against a real DynamoDB engine, not mocks.

## Decision

| Layer | Tooling | Examples |
|---|---|---|
| Unit | xUnit, `FakeTimeProvider` | Condition evaluation, intake question selection, urgency, safety triggers, slot calculation, summary labelling, definition validation |
| Definition | xUnit theories over `workflows/` | Every definition loads and passes the content rules; a `test-trade` fixture runs end to end |
| Integration | `WebApplicationFactory` + **DynamoDB Local**, unique table per test class | Tenant guard, cross-tenant 404, seed idempotency, booking races, idempotent tool calls |
| Conflict path | Test double throwing `TransactionCanceledException` (`TransactionConflict`) | Maps to *slot taken* with no partial state; DynamoDB Local cannot produce this |
| Contract | Sanitised captured Vapi payloads | Deserialisation, response shape, unknown type returns `{}` |
| Lambda | API Gateway v2 events sent to the entry point | `/health`, 401 on unauthenticated webhook, time to first request |
| Frontend | Vitest + React Testing Library + MSW | Loading, empty, error states; 401 redirect; labels |
| Manual E2E | `docs/manual-e2e-test.md` | One scripted call per trade, a safety call and a hang-up |

DynamoDB Local runs on a JRE (recommended), Docker, or LocalStack (see `docs/local-development.md`).

## Alternatives considered

- **Mocking the DynamoDB SDK in all store tests.** Fast, but would not catch wrong key expressions, condition
  expressions or transaction semantics, which are exactly where booking and isolation bugs live.
- **Testcontainers.** Convenient, but requires Docker, which is optional on this project.
- **Tests against real AWS.** Most faithful, but costs money, needs credentials and breaks the offline rule. Reserved
  for an approved Stage 2 smoke test.
- **Automated calls through Vapi.** Billed per minute and non-deterministic; replaced by captured-payload contract
  tests plus a short manual E2E script.

## Consequences

- `dotnet test` needs DynamoDB Local running for integration tests; the fixture fails fast with setup instructions.
- Each port has a reusable contract suite, which is also the migration safety net (ADR 0007).
