# ADR 0016: Platform-owned, deterministic safety policy

- **Status:** Accepted, 2026-10-28. The safety scripts need owner review before any pilot customer (task 3.6).
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D16

## Context

Callers may describe dangerous situations: gas smells, carbon monoxide, fire or smoke, electric shock, exposed
live wiring, sparking, or water reaching electrical equipment. The assistant can't reliably diagnose an
emergency, must not replace a qualified professional, and must not keep doing routine qualification or booking
when someone may be in danger. A business's instructions must not be able to weaken this.

## Decision

- Safety rules live in `workflows/safety-rules.v1.json`. They are **owned by the platform**, versioned, and record
  who reviewed them and when. Outside development, the app refuses to start with unreviewed rules.
- **Deterministic triggers** (phrase patterns and answer conditions) are checked by the backend on every intake
  update. An uncertain answer to a safety question escalates.
- On escalation the backend:
  - returns a fixed script (move away from the danger; call 911, and for gas also the gas utility, from a safe
    place);
  - stops intake;
  - refuses availability and booking requests;
  - creates a lead flagged `life_safety` from the caller ID;
  - flags the call for review.
- Content rules reject scripts that reassure or diagnose, and any wording that tells the caller to open, touch,
  test, reset or repair anything.
- After every call, the transcript is screened again, and any indicator that was missed is flagged
  `safety_review`.

## Alternatives considered

- **Rely on the model's judgement through the prompt.** Not deterministic, not testable offline, and tenant
  instructions could compete with it.
- **Let each tenant write its own emergency policy.** Could contain unsafe advice, and gives no consistent
  platform guarantee.
- **An AI classifier for safety.** Adds latency and non-determinism, and would still need the deterministic rules
  as a backstop. It may be considered later as an additional layer.

## Consequences

- Phrase matching can miss unusual wording and can over-trigger. A false trigger is preferred to a missed danger,
  and the post-call rescan catches some misses for human follow-up.
- Tenant configuration and instructions cannot change any rule or script; this is tested.
- The assistant never states or implies that a situation is safe.
