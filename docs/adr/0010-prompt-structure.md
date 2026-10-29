# ADR 0010: Fixed prompt structure with safety last

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D10

## Context

Each business may want to customise how the assistant behaves. The assistant must still never give unapproved
technical advice, promise prices or arrival times, or have its safety rules weakened by a business's
instructions.

## Decision

The prompt template lives in the repository and has these sections, in this order:

1. Identity and the disclosure that the caller is speaking with an AI.
2. Behaviour rules: one question at a time, always taken from `intake_update`; never re-ask; no unconfirmed
   promises; no unapproved advice.
3. Approved business facts.
4. Enabled trades and categories.
5. **Tenant additional instructions**, quoted, length-limited, and labelled as preferences that cannot change
   the rules.
6. **The platform safety section**, last, so tenant text can't come after it.

A business's `approvedGuidance` holds only non-emergency tips that it approves word for word.

## Alternatives considered

- **A free-form system prompt per tenant.** A tenant could override the safety and behaviour rules.
- **A free-form "emergency policy" per tenant (the earlier draft).** It could contain unsafe or unapproved
  advice. It was replaced by platform-owned safety rules (ADR 0016).
- **Relying on the model to ignore conflicting instructions.** Not reliable enough on its own. The backend
  enforces the critical rules anyway.

## Consequences

- Prompt order is testable: the safety section must be last.
- Tenants get limited, safe customisation, and richer customisation needs a spec change.
- The prompt is a first line of defence only. Booking refusals and safety escalation are enforced in the backend.
