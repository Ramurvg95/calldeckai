# ADR 0008: Internal scheduling with atomic slot claims

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D8, with storage details in D7

## Context

The assistant must never offer or confirm a time that isn't actually free. Calendar integrations (Google Calendar,
Housecall Pro, ServiceTitan) are on the roadmap, but they would delay the first working call. Hard-coded slots
are forbidden.

## Decision

`SlotCalculator` is a pure function. It computes free slots from:

- business hours in the tenant's IANA time zone;
- slot length and booking granularity;
- lead time and booking horizon;
- existing busy units;
- the current time, from `TimeProvider`.

Bookings are written atomically with slot claims (ADR 0007). Booking pre-conditions are checked in the backend:

- the intake is complete;
- the booking requirements are answered;
- the postal code is serviced;
- the call has not been escalated for safety.

The MVP has one resource per tenant.

## Alternatives considered

- **Google Calendar now.** Needs OAuth and a sync model, and delays the first call. It will be a separate change.
- **Hard-coded demo slots.** Not real availability, so not allowed.
- **Check whether a slot is free, then insert.** Two concurrent calls can both pass the check and double-book.

## Consequences

- Availability is real, backed by our own data.
- Daylight-saving transitions are handled through `TimeZoneInfo` and tested explicitly.
- Adding technicians later means adding resources, not changing the schema.
- When an external calendar arrives, it must become the source of truth, or be reconciled with it, in its own
  change.
