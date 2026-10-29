# ADR 0013: Testing strategy

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D13

## Context

Core business rules must be testable offline, and no test may depend on paid external APIs. Storage behaviour,
such as conditional writes and transactions, must be tested against something that behaves like DynamoDB.

## Decision

- **Unit tests** (xUnit v3) cover the pure domain logic: intake, safety, scheduling and outcomes.
  `FakeTimeProvider` replaces the clock.
- **Definition tests** check that every workflow and safety file loads and passes its content rules.
- **Integration tests** use `WebApplicationFactory` with **DynamoDB Local**, and a unique table per test class.
- **The conflict path** uses a test double that throws `TransactionCanceledException`, because DynamoDB Local
  never raises `TransactionConflictException` (verified, AWS docs).
- **Contract tests** run against sanitised Vapi payloads captured from real calls.
- **Lambda tests** send API Gateway v2 events through the Lambda adapter, offline.
- **Frontend tests** use Vitest, React Testing Library and MSW.
- **Manual end-to-end tests** cover scripted live calls (milestone M9). A Stage 2 cloud smoke test covers a real
  booking race.
- `dotnet test` runs in Microsoft.Testing.Platform mode (`global.json`), which xUnit v3 4.x requires on the
  .NET 10 SDK.

## Alternatives considered

- **An in-memory fake of DynamoDB.** It wouldn't reproduce conditional-write and transaction behaviour, which is
  exactly what double-booking protection depends on.
- **Testing against real AWS by default.** Needs credentials and costs money, and the owner forbids it for
  routine tests.
- **Testcontainers.** Needs Docker, which this project doesn't require.

## Consequences

- The full suite runs with no AWS credentials. DynamoDB Local needs Java (or Docker).
- One Stage 2 test against real DynamoDB is still needed to prove the race behaviour.
