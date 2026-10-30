# ADR 0004: The assistant is built per call through `assistant-request`

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D4

## Context

Each tenant has its own business facts, enabled trades and categories, and the platform has its own fixed safety
section. That configuration lives in our database. The assistant Vapi runs must always reflect the current data.

## Decision

The phone number has no saved assistant. When a call arrives, Vapi sends `assistant-request`; the backend resolves
the tenant from the dialled number (ADR 0006) and returns a **transient** assistant rendered from the database:

- the prompt (ADR 0010), listing only the tenant's enabled trades and categories and requiring `intake_update` for
  every question;
- the tools (ADR 0009), each with `server.headers` carrying the shared secret;
- a limited `serverMessages` list and recording turned off.

The header is needed because Vapi attaches org-level credentials only to server URLs that come from saved org
configuration (verified 2026-10-27).

## Alternatives considered

- **One saved assistant per tenant or per trade in Vapi.** Business logic and copy would live in Vapi, and we would
  need sync code to push every configuration change, plus handling for drift when a sync fails.
- **Vapi's visual Workflows.** Same problem: question order, branching and safety handling would live in Vapi,
  where we cannot unit-test them (ADR 0015).

## Consequences

- Configuration changes take effect on the next call with no sync step.
- The backend must answer `assistant-request` within 7.5 s (about 6 s recommended), including any Lambda cold start
  (ADR 0011).
- An unknown number gets a refusal, not a default assistant (voice-agent-integration spec).
