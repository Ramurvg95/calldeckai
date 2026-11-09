# Tasks

The code builds on `mvp-first-call-journey`, which is implemented; **archive this change only after that one** (its
specs are this change's baseline). Each milestone leaves `dotnet build` (0 warnings) and `dotnet test` (with DynamoDB
Local) green.

## 1. M1: Calendar port, fake and connection store

- [x] 1.1 Add `ICalendarProvider` (busy periods, create event, event exists, list calendars) and the connection model
  (provider, calendar id and name, status) in Application. Verify: build, and an architecture test that Application
  references no HTTP or Google types.
- [x] 1.2 Add `FakeCalendarProvider` (in-memory events; switches for slow, failing and credentials rejected) and a
  calendar contract test suite run against it: busy periods are inclusive-start/exclusive-end, created events become
  busy, an event id exists after creation, a duplicate id is not created twice. Verify: `CalendarProviderContract` tests.
- [x] 1.3 Add `ICalendarConnectionStore` on DynamoDB (`T#{t}` / `CALCONN#google`) with the refresh token encrypted by
  ASP.NET Core Data Protection (purpose includes the tenant id). Verify: store tests for save, read, delete, "another
  tenant's connection is not found", and that the stored item never contains the plain token.

## 2. M2: Availability from the connected calendar

- [x] 2.1 Merge calendar busy periods into the busy units before `SlotCalculator` runs, when a connection exists; keep
  the internal-only path when none does. Verify: unit tests for spec scenarios "A busy calendar event blocks the slot",
  "Offered times are free everywhere" and "No calendar connected", including a busy period that only partly overlaps a
  unit and one crossing a daylight-saving change.
- [x] 2.2 Wire `check_availability` to the merged availability, with the safety guard before any calendar access.
  Verify: integration tests with the fake calendar for "A busy calendar event blocks the slot", "Booking attempt after
  escalation" (the fake records zero requests) and "Another tenant's calendar is never used".

## 3. M3: Booking into the connected calendar

- [x] 3.1 Add `IScheduleStore.ReleaseAsync(appointmentId)`: deletes the appointment and its unit claims in one
  transaction. Verify: schedule store contract tests (release frees the slot for a new booking; releasing an unknown
  id does nothing; another tenant's appointment cannot be released).
- [x] 3.2 Book in the order of design C3 (guard, re-check, claim, event with id = appointment id, release on failure,
  read-by-id on an ambiguous failure). Verify: integration tests with the fake for "Booking creates a calendar event",
  "Slot filled in the calendar after availability was offered", "Calendar write fails" (slot bookable again) and an
  ambiguous failure where the event was in fact created (booking confirmed, no second event).
- [x] 3.3 Prove race and idempotency with the calendar connected. Verify: integration tests "Concurrent bookings for the
  same slot" (N parallel deliveries: one confirmation, one event) and "Duplicate booking delivery" (same `toolCallId`:
  same result, one event).
- [x] 3.4 Failure classes of design C7 and the time budget. Verify: tests with the fake set to slow (answers within the
  4 s budget with a callback suggestion), failing (same) and credentials rejected (status becomes `reconnect_needed`);
  spec scenarios "Calendar unreachable during availability" and "Connection expired".

## 4. M4: Google adapter and the connection flow

- [x] 4.1 Implement `GoogleCalendarProvider` (free/busy, insert, get by id, calendar list, token refresh) with plain
  `HttpClient` and per-call timeouts. Verify: unit tests with a stub `HttpMessageHandler` returning the documented
  response shapes, including 401/`invalid_grant`, 403, 404, 429, 5xx and a timeout, mapped to the classes of design C7.
- [x] 4.2 Add the OAuth flow of design C5: `POST /api/calendar/connect` (signed-in member), the one-time state
  item `OAUTH#{state}` (new allow-listed platform prefix, TTL 10 min, conditional delete), and
  `GET /api/calendar/callback`. Verify: integration tests "Calendar connected" (stubbed token endpoint),
  "Consent completed for the wrong business is rejected" (unknown, reused and expired state), and the updated
  architecture test for platform prefixes.
- [x] 4.3 Add `GET /api/calendar` (status, calendar name; no tokens), `GET /api/calendar/calendars`, `PUT /api/calendar`
  (choose a calendar) and `DELETE /api/calendar` (disconnect, revoke where possible). Verify: integration tests for
  "Status does not expose tokens", "Calendar disconnected", 401/403 and another tenant's member getting 404.
- [x] 4.4 Log safety: log-capture tests for a whole booking through the calendar: no token, client secret, caller
  name, number or address in any log line, at any log level. Verify:
  `CalendarToolFlowTests.A_calendar_booking_logs_no_credentials_or_caller_details`.

## 5. M5: Dashboard

- [x] 5.1 Add a Calendar settings page: status, "Connect Google Calendar", calendar choice, "Disconnect", and a visible
  "reconnect needed" state. Verify: Vitest tests with msw for each state, `npm run lint`, `npm run build` (bundle secret
  scan passes).

## 6. M6: Documentation and verification

- [x] 6.1 Document the Google Cloud project and OAuth client setup (consent screen in Testing, the three scopes, the
  localhost redirect URI, client id and secret in User Secrets) and add the calendar rows to
  `docs/cost-assumptions.md`. Verify: a second developer-style read-through runs the steps as written against the fake
  configuration; `CalendarProviderContract` and the full suite pass with no Google credentials configured (spec "Test
  suite needs no Google account").
- [ ] 6.2 **Owner:** create the Google Cloud project and OAuth client, then connect a real Google Calendar through the
  dashboard. **Owner and Claude:** check that availability skips an event added by hand, make one real phone booking
  and see its event in Google Calendar, and record the measured extra latency per tool call. Verify: the results are
  recorded in `docs/manual-e2e-test.md`.
- [x] 6.3 Run the full quality gate (`dotnet build`, `dotnet test`, `npm run lint`, `npm test`, `npm run build`) and
  record the results. Verify: all pass.

## Verification record (task 6.3, 2026-11-09)

Run in WSL from `~/src/dispatch-ai` with DynamoDB Local on port 8000 and no Google credentials configured:

| Command | Result |
|---|---|
| `dotnet build DispatchAi.slnx --no-incremental` | 0 warnings, 0 errors |
| `dotnet test --solution DispatchAi.slnx` (twice) | 930 passed, 0 failed, 0 skipped |
| `npm run lint` (in `web/`) | no problems |
| `npm test` (in `web/`) | 6 test files, 68 tests passed |
| `npm run build` (in `web/`) | built; bundle secret scan passed |
| `scripts/vapi-fixtures/check-pii.sh` | clean |
| `openspec validate google-calendar-booking` | valid |
| docs/google-calendar.md section 1, run as written | consent flow connected the fake calendar, a reused consent was refused, a booking was written (26 ms availability, 43 ms booking in the backend) |

Task 6.2 (a real Google account, a real booking by phone) is the owner's and still open.

## Workflow follow-up

- Before any pilot: the owner decides between weekly reconnecting (Testing mode, 7-day refresh tokens) and publishing
  and verifying the Google app.
- `deploy-aws-pilot` must provide a persistent, shared Data Protection key ring for the encrypted refresh tokens, and
  the Google client secret in Parameter Store.
- Later: a Microsoft 365 adapter behind the same port.
