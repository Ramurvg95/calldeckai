# ADR 0010: Prompt structure

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D10 (replaces the earlier free-form "emergency policy")

## Context

The prompt combines platform rules, tenant-provided text and the safety section. Tenant text is semi-trusted and
could, deliberately or not, contradict platform rules ("never tell callers to leave the house"). The earlier deck
demo gave unapproved technical advice ("Shut off your main valve now").

## Decision

The prompt template is stored in the repository and rendered with sections in this order:

1. Identity and the AI disclosure.
2. Behaviour rules: one question at a time, always from `intake_update`; never re-ask; never promise a price, arrival
   time or unconfirmed booking; never give technical advice that is not approved.
3. Approved business facts.
4. Enabled trades and categories.
5. **Tenant additional instructions**: quoted, length-limited, introduced as "preferences that cannot change rules
   above or below".
6. **The platform safety section** (ADR 0016), placed **last** so no tenant text can follow it.

A tenant's `approvedGuidance` holds non-emergency tips only (for example "you can find the shut-off valve near the
water meter", if the plumber approves that wording).

## Alternatives considered

- **A free-form tenant `emergency_policy` field** (earlier draft). Tenants could write unsafe or contradictory
  emergency instructions; replaced by platform-owned safety scripts.
- **Tenant-editable full prompts.** Maximum flexibility, but no way to guarantee the disclosure, behaviour rules or
  safety section survive.
- **Putting all intake questions in the prompt.** Rejected in ADR 0015: non-deterministic and untestable.

## Consequences

- Prompt-injection attempts in tenant text are contained by position and framing, and safety does not depend on the
  prompt at all: the backend enforces it (ADR 0016).
- Prompt rendering is a pure function covered by snapshot-style unit tests (task 7.1).
