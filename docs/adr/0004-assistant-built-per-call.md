# ADR 0004: Assistant built per call from our database

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D4

## Context

Each business has its own facts, enabled trades and preferences, and these change over time. Vapi must be a voice
platform only: business data and rules live in this backend.

## Decision

The Vapi phone number has no saved assistant. Its server URL points at our webhook. On `assistant-request`, the
backend resolves the tenant from the dialled number and returns a **transient assistant**. Its prompt is rendered
from the tenant's profile, enabled trades and the platform safety section. Its tools carry
`server.headers: { "X-Vapi-Secret": … }`.

Verified 2026-10-28 (docs.vapi.ai/server-url/server-authentication): Vapi attaches org credentials only to
server URLs that come from saved configuration. Tools on an inline (transient) assistant must therefore carry
their own header.

## Alternatives considered

- **One saved Vapi assistant per tenant, synced through the Vapi API.** The configuration would live in two
  places, and we'd need sync code and drift detection.
- **One shared saved assistant with variables.** This still needs a per-call lookup, and it hides behaviour in
  Vapi's settings.
- **Vapi Workflows.** These would move business logic into Vapi.

## Consequences

- A profile edit takes effect on the very next call, and there is no sync code.
- Building the assistant must fit Vapi's 7.5-second limit. It takes one key lookup plus string templating, well
  under 100 ms when the server is warm. Lambda cold starts are measured (ADR 0011).
- The secret appears in the assistant response sent to Vapi over TLS, so logs must redact it (ADR 0005).
