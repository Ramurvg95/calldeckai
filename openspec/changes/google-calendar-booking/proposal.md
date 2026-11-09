# Proposal: Google Calendar booking

## Why

Today the AI receptionist books into our own internal schedule, which only knows about bookings it made itself. A real
business already runs its day from a calendar: the owner adds jobs, holidays and personal appointments there by hand.
Offering a caller a time that the owner has already filled is worse than offering none. The owner asked (2026-11-08)
for the assistant to check the business's own calendar for availability and to put each booking into it.

## What Changes

- A business can **connect one Google Calendar** from the dashboard (OAuth 2.0 with PKCE), see whether it is connected
  or needs reconnecting, and disconnect it. One calendar per business, matching today's single schedule.
- When a calendar is connected, it is **the source of truth for availability**: `check_availability` offers only times
  that are inside business hours, free in the connected calendar, and not already booked by us.
- `book_appointment` re-checks the calendar for the chosen time, claims the slot in our schedule (which still decides
  races between concurrent bookings), and **writes an event into the calendar**. A booking is confirmed to the caller
  only when both have succeeded; otherwise nothing is kept and the caller is offered a callback.
- Calendar access sits behind a **calendar port**, so Microsoft 365 can be added later as another adapter. Everything
  is built and tested offline against a **fake calendar**; the Google adapter is tested against recorded HTTP
  responses. No test calls Google.
- If the connected calendar cannot be reached in time, or the connection has expired, the assistant offers a callback
  instead of guessing; the dashboard shows that the calendar needs attention.
- A business with no calendar connected keeps today's behaviour (internal schedule only).
- Docs: setup of the Google Cloud project and OAuth client (an owner task, later), and the cost entries (the Calendar
  API is free at our volume).

## Out of scope

- Microsoft 365, Apple iCloud, CalDAV and other calendars (the port allows them later).
- More than one calendar per business, per-technician calendars, technician assignment and travel time.
- Changing or cancelling appointments by phone, and two-way sync of edits made in Google back into our records (an
  event moved or deleted in Google only affects future availability).
- Sending invitations or reminders to callers (`sendUpdates` stays off).
- Publishing and verifying the Google OAuth app for public use; in Google's "Testing" mode refresh tokens last 7 days,
  so the owner decides before any pilot (see design).
- Deploying to AWS (Stage 2 is the separate `deploy-aws-pilot` change).

## Capabilities

### New Capabilities

- `calendar-integration`: connecting a business's external calendar, using it as the source of truth for availability,
  writing bookings into it, and behaving safely when it is unavailable.

### Modified Capabilities

None in `openspec/specs/` yet: `scheduling`, `voice-agent-integration` and `dashboard-web` are still part of the
unarchived change `mvp-first-call-journey`. **This change is applied after that change is archived**, so the existing
booking guarantees (no double booking, safety refusal first, the tool contract) are the baseline it builds on; its
requirements are written as additions in `calendar-integration`.

## Impact

- **Code:** a new calendar port and adapters (fake and Google) in Infrastructure; the scheduling service merges calendar
  busy times and adds a cancel/release of a claimed slot; `book_appointment` and `check_availability` gain the calendar
  steps; a new connection store (`T#{t}` / `CALCONN#`) and OAuth state store (a new platform key prefix); dashboard API
  endpoints and a calendar settings page.
- **Dependencies:** none required at the HTTP level (plain `HttpClient` against the Calendar and OAuth endpoints).
  Encryption of refresh tokens uses ASP.NET Core Data Protection, already part of the framework.
- **External accounts:** a Google Cloud project with an OAuth client (owner, later). Until then the change is
  completed against the fake calendar.
- **Cost:** Google Calendar API standard use is free (up to 1,000,000 requests per day per project); about two calls per
  booking. No new AWS fixed cost in Stage 1; Stage 2 token-encryption key storage is decided in `deploy-aws-pilot`.
