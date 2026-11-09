# Spec Delta

## Purpose

Lets a business use its own external calendar as the source of truth for when it can take a job: the assistant offers
only times that are free in that calendar, writes every booking into it, and degrades to a callback when the calendar
cannot be used.

## ADDED Requirements

### Requirement: A business can connect one calendar
A member of a business SHALL be able to connect one Google Calendar to that business through the provider's consent
flow, and to see and end that connection. The business the calendar is connected to SHALL be the signed-in member's
business; nothing in the consent redirect other than the one-time state value issued for that member SHALL select it.
The state value SHALL be single-use and expire after 10 minutes. Connecting a calendar while one is connected SHALL
replace the previous connection.

#### Scenario: Calendar connected
- **GIVEN** a member of tenant A is signed in to the dashboard
- **WHEN** they start the connection, approve access at Google, and choose a calendar
- **THEN** tenant A's calendar status is "connected" with the chosen calendar's name

#### Scenario: Consent completed for the wrong business is rejected
- **GIVEN** a connection was started by a member of tenant A
- **WHEN** the consent redirect arrives with a state value that was never issued, was already used, or has expired
- **THEN** no calendar is connected to any tenant, and the member sees that the connection failed

#### Scenario: Another tenant's calendar is never used
- **GIVEN** tenant A has a connected calendar and tenant B has none
- **WHEN** a caller asks tenant B's number for availability
- **THEN** tenant A's calendar is not read or written, and tenant B's availability comes from its internal schedule

#### Scenario: Calendar disconnected
- **WHEN** a member disconnects the calendar
- **THEN** the business's stored credentials are deleted, access is revoked at the provider where possible, and later
  calls use the internal schedule

### Requirement: Calendar credentials are protected
Calendar credentials (refresh and access tokens, the OAuth client secret) SHALL be stored encrypted, SHALL never be
returned by any API, and SHALL never be written to logs. Event contents written to the calendar (the caller's name,
number and address) SHALL NOT be logged.

#### Scenario: Status does not expose tokens
- **WHEN** the dashboard reads the calendar status
- **THEN** the response contains the provider, the calendar name and the status, and no token or secret

#### Scenario: Logs carry no credentials or caller details
- **WHEN** a call checks availability and books through the connected calendar
- **THEN** the logs name the tenant, the call and the outcome, and contain no token, secret, caller name, number or
  address

### Requirement: Availability comes from the connected calendar
When a calendar is connected, a time SHALL be offered only if it is within the business's hours, inside the booking
horizon, not claimed by an existing booking, and free in the connected calendar for the whole appointment. When no
calendar is connected, availability SHALL be computed from the internal schedule as before.

#### Scenario: A busy calendar event blocks the slot
- **GIVEN** tenant A's connected calendar has an event from 10:00 to 11:00 on Monday, and Monday is a business day
- **WHEN** availability is checked for Monday
- **THEN** no offered time overlaps 10:00–11:00

#### Scenario: Offered times are free everywhere
- **GIVEN** a connected calendar with free time on Monday afternoon
- **WHEN** availability is checked
- **THEN** every offered time is within business hours, free in the calendar and not booked internally

#### Scenario: No calendar connected
- **GIVEN** tenant B has no connected calendar
- **WHEN** availability is checked
- **THEN** the offered times are the same as the internal schedule gives

### Requirement: Bookings are written into the connected calendar
When a calendar is connected, a booking SHALL be confirmed to the caller only after the slot was confirmed free in the
calendar at booking time, the slot was claimed in the internal schedule, and an event for the appointment exists in the
calendar. The event SHALL carry the appointment time, the service address as its location, and a summary of the
problem and the caller's callback details.

#### Scenario: Booking creates a calendar event
- **GIVEN** tenant A's calendar is connected and Tuesday 14:00 is free
- **WHEN** `book_appointment` is called for Tuesday 14:00 with a complete intake
- **THEN** the caller's booking is confirmed, one appointment exists, and one event exists in the calendar for
  Tuesday 14:00 with the service address as its location

#### Scenario: Slot filled in the calendar after availability was offered
- **GIVEN** Tuesday 14:00 was offered to the caller
- **AND** the owner then added an event at Tuesday 14:00 in the calendar
- **WHEN** `book_appointment` is called for Tuesday 14:00
- **THEN** no appointment is created, and the result offers other free times

#### Scenario: Concurrent bookings for the same slot
- **WHEN** two callers book the same free slot at the same time
- **THEN** exactly one booking is confirmed and exactly one calendar event exists for that slot

#### Scenario: Duplicate booking delivery
- **GIVEN** a booking with tool-call id `tc9` was confirmed and its event written
- **WHEN** the same delivery arrives again
- **THEN** the same confirmation is returned and the calendar still has one event for it

### Requirement: A failed calendar write leaves nothing booked
If the calendar event cannot be written, the slot claim SHALL be released, no appointment SHALL remain, and the result
SHALL tell the assistant to offer a callback.

#### Scenario: Calendar write fails
- **GIVEN** the slot is free and claimed internally
- **WHEN** writing the calendar event fails
- **THEN** the claim is released, no appointment exists, the slot can be booked again, and the result tells the
  assistant to offer a callback

### Requirement: Safety refusal comes before any calendar access
For a call escalated for safety, availability and booking SHALL be refused with the escalation script without reading
from or writing to the connected calendar.

#### Scenario: Booking attempt after escalation
- **GIVEN** a call escalated for `electrical_arcing` on a tenant with a connected calendar
- **WHEN** `check_availability` or `book_appointment` is called
- **THEN** the result is the escalation script, and no request is sent to the calendar provider

### Requirement: An unavailable calendar never causes a wrong booking
If the connected calendar cannot be reached within the tool's time budget, returns an error, or the connection has
expired or been revoked, the system SHALL NOT offer times or book from the internal schedule alone. The tool SHALL
answer within its budget with an error that suggests a callback, and the dashboard SHALL show that the calendar needs
attention (for an expired or revoked connection: "reconnect").

#### Scenario: Calendar unreachable during availability
- **GIVEN** tenant A's calendar is connected
- **WHEN** the calendar provider does not answer within the time budget
- **THEN** `check_availability` returns HTTP 200 with an error that suggests a callback, within the budget

#### Scenario: Connection expired
- **GIVEN** the provider rejects tenant A's stored credentials as expired or revoked
- **WHEN** availability is checked
- **THEN** no times are offered, the result suggests a callback, and the dashboard calendar status is "reconnect
  needed"

### Requirement: Calendar behaviour is testable offline
Every requirement above SHALL be verifiable without contacting the calendar provider: against a fake calendar, and for
the provider adapter against recorded responses.

#### Scenario: Test suite needs no Google account
- **WHEN** the full test suite runs with no network access to Google and no Google credentials configured
- **THEN** every calendar test passes
