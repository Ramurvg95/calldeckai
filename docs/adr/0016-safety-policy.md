# ADR 0016: Platform-owned safety policy, enforced by the backend

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D16

## Context

Callers may describe life-threatening situations: gas smells, carbon monoxide, fire, electric shock, live wiring,
arcing, water reaching electrical equipment. The assistant must not reassure, diagnose or give technical
instructions, and routine qualification and booking must stop. Tenants must not be able to weaken this.

## Decision

- `workflows/safety-rules.v1.json` is platform-owned and not tenant-editable. Each rule has an `id`, a `level`
  (`life_safety`), `triggers` (case-insensitive word-boundary phrase patterns and/or answer conditions), a `scriptId`
  and `review` metadata (`reviewedBy`, `reviewedOn`), required outside Development.
- Initial rules: `gas_odor`, `carbon_monoxide`, `fire_smoke`, `electric_shock`, `exposed_live_wiring`,
  `electrical_arcing`, `water_electrical_contact`, each with a fixed script (for example "Leave the building now and
  do not use switches or phones inside. From outside, call 911 or the gas utility.").
- **Content rules at load time:** scripts must not reassure ("probably fine", "nothing serious") or diagnose;
  scripts and electrical definitions must not tell the caller to open, touch, test, reset or repair anything.
- **Enforcement points, all deterministic and in the backend:**
  1. `intake_update` screens every statement and answer; screening is pure and works even when storage is down.
  2. `check_availability` and `book_appointment` refuse when the session is escalated.
  3. On escalation, a lead flagged `life_safety` is created from the caller ID, and the assistant is told to read the
     script and end the call.
  4. After the call, the transcript is screened again; anything missed gets `safety_review`.
- **The prompt alone is never relied on.**

## Alternatives considered

- **Prompt-only safety instructions.** The LLM may ignore or soften them, and they cannot be tested.
- **An LLM classifier for danger.** Could catch unusual phrasing, but is non-deterministic, adds latency and cost to
  every turn, and cannot be audited rule by rule. May complement phrase matching later, never replace it.
- **Tenant-defined emergency policies** (earlier draft). Unreviewed, inconsistent and possibly unsafe advice.

## Consequences

- Phrase matching can miss unusual wording and can trigger on harmless phrases. A false trigger is preferred over a
  missed danger; the post-call rescan and dashboard flags catch misses for human follow-up.
- **The safety copy must be reviewed by the owner, ideally with a licensed professional, before any pilot customer
  goes live** (task 3.6). The app refuses to start outside Development without review metadata.
- Urgent and safety leads appear only in the dashboard in the MVP; real-time alerts must be added before a real pilot.
