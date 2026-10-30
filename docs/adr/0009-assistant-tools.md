# ADR 0009: Tools exposed to the assistant

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D9

## Context

The LLM in Vapi decides *when* to call a tool and *what arguments* to pass. Those arguments are generated text and
must be treated as untrusted input. Vapi expects HTTP 200 with
`{ "results": [ { "toolCallId", "result" | "error" } ] }` and flat string values (verified 2026-10-27).

## Decision

Four tools. Each result is a flat string containing compact JSON.

| Tool | Arguments (untrusted) | Result |
|---|---|---|
| `intake_update` | `statement`; `answers[] {questionId, value, uncertain?}`; optional `tradeHint`, `categoryHint` | Exactly one of `ask` (with `pending`, ≤ 6), `clarify`, `not_offered`, `safety` (`script`, `endCall:true`) or `complete` (`next`: `offer_booking` / `capture_lead` / `handoff`) |
| `check_availability` | `date?` | Up to 3 spoken-friendly slots with opaque `slotId`s, or a refusal |
| `book_appointment` | `slotId`, `name`, `phone?`, `address`, booking-requirement answers | Confirmation, *slot taken* with alternatives, or a refusal with the reason |
| `capture_lead` | `name`, `phone?`, `address?` | Confirmation that the team will call back. **No time is promised.** |

Rules:

- `tenantId` is never a parameter; urgency, trade and category always come from the intake session.
- Phone numbers are normalised to E.164 (`libphonenumber-csharp`, US default region); text is length-capped.
- One result per `toolCallId`, `result` XOR `error`, HTTP 200 always, a 4 s budget per tool with a callback fallback.
- Tool calls are idempotent: the stored result is returned for a repeated `toolCallId`.

## Alternatives considered

- **Fewer, broader tools** (for example one `handle_turn` tool). Simpler surface, but booking and lead capture would
  hide inside intake, making refusals and idempotency harder to reason about and test.
- **Letting the LLM supply urgency, trade or tenant in arguments.** Rejected: prompt injection ("book for tenant B",
  "this is not urgent") could then change business outcomes.
- **Returning structured JSON objects instead of strings.** Vapi's documented contract is flat strings, so we encode
  compact JSON inside the string.

## Consequences

- The backend, not the prompt, decides every state transition; tools refuse illegal ones.
- Each turn costs one tool round trip (warm p95 budget 300 ms); `pending` lets the assistant submit volunteered
  answers in one call.
