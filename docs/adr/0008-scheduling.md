# ADR 0008: Internal scheduling with a pure slot calculator

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D8 (and the slot-claim model in D7)

## Context

The assistant offers appointment times and books them during the call. Offered times must respect business hours,
time zone (including daylight saving), lead time and horizon, and a booking must never collide with another.
External calendars are out of scope for the MVP.

## Decision

- `SlotCalculator` is a pure Domain function. Inputs: business hours, IANA time zone, slot length, booking granularity
  (default 30 min), lead time, horizon, busy units and the current time (`TimeProvider`). It returns at most 3 slots.
- Bookings are stored in our own table as slot claims (ADR 0007), which makes the booking atomic.
- **Booking pre-conditions** are checked before the booking transaction runs:
  - intake is complete and its next action is `offer_booking`;
  - the tenant's booking requirements are answered;
  - the address is in the serviced postal codes;
  - the session is not escalated (ADR 0016).
- One resource (calendar) per tenant in the MVP. More technicians later means more `RES#` partitions.

## Alternatives considered

- **Google Calendar or Outlook as the source of truth.** Out of scope for the MVP; it would add OAuth, sync and an
  external dependency inside the call's latency budget, and external calendars cannot enforce our conflict rule
  atomically.
- **Letting the LLM pick times from a list of opening hours in the prompt.** Non-deterministic, untestable, and it
  cannot know about other bookings.
- **A scheduling SaaS (for example Calendly).** Another paid dependency and integration for a problem that is a small
  pure function plus one conditional transaction.

## Consequences

- Availability and daylight-saving behaviour are covered by fast unit tests with `FakeTimeProvider`.
- An external calendar integration later becomes a source of busy units, not a replacement for the claim model.
