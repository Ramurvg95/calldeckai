# ADR 0009: The four assistant tools

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D9

## Context

The AI model decides when to call tools, and it generates their arguments. **Tool arguments are untrusted
input.** Every tool call adds a network round-trip to the conversation.

## Decision

Expose exactly four tools. Each result is a flat string containing compact JSON.

| Tool | Purpose |
|---|---|
| `intake_update` | Record answers and get exactly one next step: ask, clarify, not offered, safety escalation, or complete |
| `check_availability` | Up to 3 speakable slots, each with an opaque `slotId` |
| `book_appointment` | Book an offered slot. Returns a confirmation, "slot taken" with alternatives, or a refusal with the reason |
| `capture_lead` | Record a callback request without promising a time |

- `tenantId` is never a parameter.
- Urgency, trade and category always come from the backend's intake session, never from the arguments.
- Phone numbers are normalised to E.164, enumerated values are checked, and free text is length-capped.

## Alternatives considered

- **A `get_business_info` tool.** An extra round-trip on every call. Business facts go in the prompt instead.
- **Letting the model set urgency or tenant.** Model output is untrusted, and both decisions belong to the backend.
- **Many fine-grained tools (one per question).** More round-trips, and the model has to choose between more tools.

## Consequences

- A small, testable tool surface. The specs cover unknown tools, invalid arguments and duplicate deliveries.
- Prompt-injection attempts ("book this for another business") can't change the tenant or bypass the checks.
