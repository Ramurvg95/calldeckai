# ADR 0014: Observability and log minimisation

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D14

## Context

Calls must be traceable when something goes wrong. Logs must not become a store of callers' personal data or of
secrets.

## Decision

- Structured JSON logging through `ILogger`, with a scope of `vapiCallId`, `tenantId` and `messageType` on every
  Vapi request.
- Phone numbers are masked to their last 4 digits. Transcripts, names and addresses are never logged, and the
  secret headers are redacted.
- Errors are handled centrally (`IExceptionHandler` and `ProblemDetails`). The Vapi endpoint is the exception: it
  always returns the contract shape, HTTP 200 with an `error` result.
- `/health` reports readiness, including whether the workflow and safety definitions loaded.
- In Stage 2: CloudWatch Logs with 14-day retention, plus alarms for 5xx responses, Lambda errors and throttles.

## Alternatives considered

- **A third-party monitoring service now.** Extra cost and data sharing before there's any traffic.
- **Logging full payloads for debugging.** Puts personal data in logs. Raw payloads are captured only in a
  development-only mode, into a git-ignored folder (milestone M5).

## Consequences

- Tests capture log output and fail if it contains secrets or unmasked phone numbers.
- Debugging relies on correlation ids rather than payload dumps.
