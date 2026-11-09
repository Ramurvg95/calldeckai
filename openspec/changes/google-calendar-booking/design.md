# Design: Google Calendar booking

## Context

See proposal.md for the motivation. What exists after `mvp-first-call-journey`:

- **Scheduling** works on fixed-length units (30 minutes): `SlotCalculator` turns business hours, the time zone and a
  set of *busy units* into free slots, and `IScheduleStore.TryBookAsync` claims every unit of an appointment in one
  DynamoDB transaction with `attribute_not_exists`, so two overlapping bookings can never both succeed. There is no way
  yet to release a claim.
- **`BookingGuard`** refuses availability and booking for an escalated call, an incomplete intake or an address outside
  the service area, before the schedule is touched.
- **Tools** run in `VapiToolDispatcher` with a 4 s budget each (Vapi waits 20 s), a fallback text on failure or
  timeout, and once-per-`toolCallId` execution for state-changing tools (`IToolResultStore`).
- **Tenancy**: every tenant item is under `T#{tenant}` through `TenantScopedTable`; platform items use an allow-listed
  set of prefixes in `PlatformTable`, enforced by architecture tests.

## Goals / Non-Goals

**Goals:**

- The connected calendar decides availability, and every confirmed booking exists both in our schedule and in the
  calendar.
- Our schedule claim stays the arbiter of races; the calendar adds busy time, it does not replace the claim.
- Every failure ends in either "booked in both" or "nothing kept, callback offered", within the tool budget.

**Non-Goals:**

- Background synchronisation or webhooks from Google (push notifications). Availability is read live on each request.
- Editing or deleting appointments, or reacting to events moved in Google, beyond them blocking future slots.

## Decisions

### C1. A calendar port with a fake and a Google adapter

`ICalendarProvider` (Application) with: `GetBusyAsync(connection, fromUtc, toUtc)`, `CreateEventAsync(connection,
eventId, details)`, `EventExistsAsync(connection, eventId)` and `ListCalendarsAsync(connection)`, plus
`ICalendarConnectionStore` for the tenant's connection. Implementations:

- `FakeCalendarProvider` (tests and local development without Google): in-memory events, and switches for "slow",
  "failing" and "credentials rejected".
- `GoogleCalendarProvider`: plain `HttpClient` calls to the Calendar API and the OAuth token endpoint, no SDK.

A shared contract test suite runs against the fake; the Google adapter is unit-tested with a stub
`HttpMessageHandler` returning the documented response shapes. Microsoft 365 later is a third adapter.

*Alternatives:* the Google .NET client library (heavier, and its own retry and credential handling would sit inside
our 4 s budget, harder to control); calling Google directly from the scheduling service (no fake, no offline tests).

### C2. Availability = business hours − our claims − calendar busy time

For a tenant with a connection, availability does one free/busy query for `[now, now + horizon + slot length)` on the
connected calendar, converts each busy period to the units it overlaps, and adds them to the busy units from our
store before `SlotCalculator` runs. Our own bookings also appear as calendar events; counting them twice is harmless.
No connection: unchanged.

**Verified 2026-11-08** (developers.google.com, Calendar API reference `freebusy/query`): `POST
https://www.googleapis.com/calendar/v3/freeBusy` with `timeMin`, `timeMax` (RFC 3339) and `items[].id`; the response
gives `calendars.{id}.busy[]` with an inclusive `start` and an exclusive `end`, and `calendars.{id}.errors[]`.
Accepted scopes include `calendar.freebusy`. **Unverified:** whether "free" (transparent) and all-day events appear as
busy; tests use the documented busy list only.

### C3. Booking order: guard → re-check → claim → event, with release on failure

1. `BookingGuard` (safety, intake, service area): no calendar access if it refuses (spec: safety comes first).
2. Free/busy query for the appointment's window only. Busy → "slot taken" with fresh alternatives.
3. `TryBookAsync` claims the units: still the only race arbiter. Lost → "slot taken".
4. `CreateEventAsync` with the event id derived from the appointment id (C4).
5. If step 4 fails: if the failure was ambiguous (a timeout or a 5xx after the request was sent), `EventExistsAsync`
   decides whether it was created after all. If it does not exist, **release** the claim: a new
   `IScheduleStore.ReleaseAsync(appointmentId)` deletes the appointment and its unit claims in one transaction. Then
   "booking could not be confirmed, offer a callback".

Each Google call gets its own timeout (default 1.5 s, configurable) so steps 2–5 fit in the 4 s tool budget. If the
dispatcher's budget expires while an event write is in flight, the tool's own cleanup still runs on a separate short
token, as the dispatcher's claim release does (task 7.5).

*Alternatives:* writing the calendar event first and our claim second (two concurrent callers would both create
events, and one would have to be deleted); an outbox with a background writer (no background worker on Lambda in the
pilot, and the caller would be told "booked" before the calendar had it).

### C4. Event id = appointment id, so retries are safe

**Verified 2026-11-08** (Calendar API reference `events/insert`): a client may set the event `id`; allowed characters
are base32hex (lowercase `a`–`v`, digits), length 5–1024, unique per calendar; Google "cannot guarantee that ID
collisions will be detected at event creation time". Our appointment ids are 32 lowercase hexadecimal characters, a
subset of base32hex, so the appointment id is used as the event id. A repeated delivery (`toolCallId` already handled by
`IToolResultStore`) never inserts again; an ambiguous failure is resolved with a read by id (C3, step 5), not by a
second insert. `sendUpdates` defaults to `false` (verified, same page): no invitations are sent. Required scope for
inserting: one of `calendar`, `calendar.events`, `calendar.app.created`, `calendar.events.owned` (verified).

Event content: summary "{problem label}: {caller name}", location the service address, description the technician
summary, the callback number and "Booked by Dispatch AI". This puts caller details into the business's own calendar,
which is the point; they are never logged (spec).

### C5. Connecting: OAuth 2.0 authorization-code flow with PKCE and a one-time state

1. Dashboard `POST /api/calendar/connect` (signed-in member): the API creates a random `state` and a PKCE
   verifier, stores them as a platform item `OAUTH#{state}` with the tenant id, the member's user id and a 10-minute
   TTL, and returns Google's authorization URL.
2. Google redirects the browser to `GET /api/calendar/callback?code&state` (no bearer token: a browser
   redirect). The API deletes the state item with a condition (`attribute_exists`), so it works once; an unknown,
   reused or expired state connects nothing. The tenant comes **only** from that stored state (project rule: never
   from request parameters).
3. The code is exchanged for tokens (with the PKCE verifier and the client secret). The connection is stored for that
   tenant with the primary calendar selected; the dashboard then lists the member's calendars and lets them pick one.

`OAUTH#` becomes a new allow-listed `PlatformTable` prefix; the architecture tests are updated to include it.

Scopes requested: `calendar.freebusy` (availability), `calendar.events.owned` (create events on calendars the user
owns) and `calendar.calendarlist.readonly` (list calendars to choose from), the narrowest set that covers the spec.
**Verified 2026-11-08** that these scopes exist (Calendar API "Choose scopes" page). **Unverified:** their
sensitivity class, and therefore whether Google requires app verification before the app can be published.

Redirect URI in Stage 1: `http://localhost:5173/api/calendar/callback` (the dashboard's dev server proxies
`/api` to the API), so no tunnel is needed. **Unverified:** that Google accepts an `http://localhost` redirect for a
"Web application" client (believed so; checked when the owner creates the client).

**Verified 2026-11-08** (developers.google.com/identity/protocols/oauth2): an app whose consent screen is in
"Testing" status "is issued a refresh token expiring in 7 days"; there is a limit of 100 refresh tokens per Google
account per client; a token unused for six months expires. See Risks.

### C6. Tokens: encrypted refresh token per tenant, access token only in memory

`T#{tenant}` / `CALCONN` holds the provider, calendar id and name, status (`connected`, `reconnect_needed`) and
the refresh token encrypted with ASP.NET Core Data Protection (purpose string including the tenant id, so one
tenant's ciphertext cannot be decrypted as another's). Access tokens are cached in memory per instance until shortly
before expiry. The OAuth client id and secret come from User Secrets (Stage 1) and Parameter Store (Stage 2).

Stage 1 keeps the Data Protection key ring in the default local folder. **Stage 2 must provide a persistent, shared key
ring** (for example in Parameter Store, or protected by KMS); that choice and its cost belong to `deploy-aws-pilot`.

*Alternatives:* storing tokens in plain text (rejected); a KMS customer key now (a fixed monthly cost before any
customer, and no AWS in Stage 1).

### C7. Failure classes decide the answer

| Provider outcome | Effect on the call | Effect on the connection |
|---|---|---|
| Timeout, network error, HTTP 5xx, HTTP 429 | No times offered / no booking; error suggests a callback | Unchanged |
| `invalid_grant` on refresh, HTTP 401 | Same | Status `reconnect_needed`, shown in the dashboard |
| HTTP 403/404 for the calendar | Same | Status `reconnect_needed` (calendar removed or access lost) |

The internal schedule is never used alone while a connection exists: that could offer a time the owner has filled.

### C8. Cost and limits

**Verified 2026-11-08** (Calendar API "Manage quotas"): standard use is free; 10,000 requests per minute per project
and 600 per minute per user; up to 1,000,000 requests per day per project without extra charges (charges for exceeding
quota limits are "planned … later in 2026"). Expected use: one free/busy call per availability check; one free/busy,
one insert (and rarely one read) per booking; one token refresh per instance per hour. At the pilot volume (≈ 1,500
calls a month) this is a few thousand requests a month.

## Risks / Trade-offs

- **[Testing-mode tokens expire after 7 days]** → The dashboard shows "reconnect needed" and calls fall back to
  callbacks. Before a pilot the owner either reconnects weekly or publishes and verifies the app (out of scope here).
- **[The owner adds an event in Google between our re-check and our insert]** → Both stay in the calendar (an overlap
  in Google, never a double booking in our schedule). The window is about one second; accepted and documented.
- **[A Google outage stops all bookings for connected tenants]** → Callbacks are captured as leads; the design prefers
  that to booking blind.
- **[Extra latency per tool call]** → One Google round trip per availability check and two per booking, each capped
  by its timeout; the tool log (task 10.2) measures it on real calls.
- **[Ambiguous insert failures]** → Resolved by reading the event by its deterministic id before releasing the claim.
- **[An ambiguous write we cannot check]** → If the event write times out and the follow-up read also fails, our claim
  is released (the caller is never told "booked" for a slot we may not hold); a stray event may then stay in the
  owner's calendar. Rare; the owner deletes it by hand.
- **[HTTP client logs show calendar ids]** → .NET logs each outgoing request URL at Information level, and a Google
  calendar id is often the owner's email address. `System.Net.Http.HttpClient` logging is set to Warning in
  `appsettings.json`; header values (tokens) are redacted by .NET regardless.
- **[Data Protection keys lost]** → Stored refresh tokens cannot be decrypted; the tenant must reconnect. Stage 1 only
  affects the developer's machine.

## Migration Plan

Additive. Tenants without a connection behave exactly as before, so the change can ship with no tenant connected. To
roll back for one tenant, disconnect its calendar; for all, a `Calendar:Enabled` setting (default on once shipped)
makes every tenant use the internal schedule. The new DynamoDB items need no schema change (single table).

## Open Questions

- Which calendar to add next (Microsoft 365 is the likely candidate) can be decided after the first pilot.
