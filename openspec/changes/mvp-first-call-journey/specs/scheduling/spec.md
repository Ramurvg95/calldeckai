# Spec Delta

## Purpose

Calculates real appointment availability from each business's own hours, time zone and existing bookings. It also books appointments without ever double-booking a slot, so the assistant never promises a time that is not actually free.

## ADDED Requirements

### Requirement: Availability is derived from business hours and bookings
The system SHALL offer only slots that meet all of these conditions:
- the slot is the tenant's configured appointment length and is aligned to the booking granularity;
- it falls entirely within business hours in the tenant's time zone;
- it starts at least the configured lead time after the current time;
- it lies within the booking horizon;
- it does not overlap an active appointment.

#### Scenario: Slots respect business hours and time zone
- **GIVEN** a tenant in `America/Chicago` that is open 08:00–17:00 on Monday, with 2-hour slots
- **WHEN** availability for that Monday is requested
- **THEN** the offered slots start at 08:00, 10:00, 12:00 and 14:00 local time, and none ends after 17:00

#### Scenario: Booked slot is not offered
- **GIVEN** an active appointment from 10:00 to 12:00 local time
- **WHEN** availability for that day is requested
- **THEN** the 10:00 slot is not offered

#### Scenario: Closed day
- **WHEN** availability is requested for a day with no business hours
- **THEN** no slots are returned, and the result says the business is closed that day

#### Scenario: Daylight-saving transition
- **GIVEN** a tenant in `America/New_York`
- **WHEN** availability is requested for the day the clocks change
- **THEN** every slot is correct in local wall-clock time and is stored in UTC

### Requirement: Availability results are limited for speech
The availability result SHALL contain no more than a configured number of slots (default 3), ordered earliest first. Each slot SHALL be expressed in the business's local time, in a form suitable for speaking.

#### Scenario: Many free slots
- **GIVEN** 10 free slots on the requested day
- **WHEN** availability is requested
- **THEN** exactly 3 slots are returned, earliest first

### Requirement: Booking requires a completed, non-escalated intake
A booking SHALL be accepted only when all of these are true:
- the call's intake session is complete;
- the intake's next action is `offer_booking`;
- the tenant's booking requirements have been answered;
- the service address is within the tenant's serviced postal codes;
- the session has not been escalated for safety.

#### Scenario: Booking before intake is complete
- **GIVEN** an intake session with required questions still unanswered
- **WHEN** `book_appointment` is called
- **THEN** no appointment is created, and the result names the next intake question

#### Scenario: Address outside the service area
- **GIVEN** a tenant serving postal codes 62701 and 62702
- **WHEN** a booking is requested for an address in 90210
- **THEN** no appointment is created, and the result says the address is outside the service area

### Requirement: Booking creates a confirmed appointment
Booking SHALL create a confirmed appointment for an offered slot. The appointment SHALL be linked to:
- a customer identified by the callback phone number (created if new);
- the originating call;
- the intake summary.

The result SHALL confirm the local date and time.

#### Scenario: Successful booking
- **GIVEN** a completed intake and a free 14:00 slot
- **WHEN** a booking for 14:00 with name, phone and address is requested
- **THEN** a confirmed appointment exists, and the result confirms the local time

#### Scenario: Booking outside offered availability
- **WHEN** a booking is requested for 03:00 on a day the business opens at 08:00
- **THEN** no appointment is created, and the result explains that the time is unavailable and offers alternatives

### Requirement: Double booking is impossible
The system SHALL guarantee, through an atomic conditional write, that two active appointments for the same tenant resource never overlap. This guarantee SHALL hold even when booking requests run concurrently. A request that loses a conflict for any reason SHALL receive a slot-taken result with alternatives, never an error.

#### Scenario: Concurrent bookings for the same slot
- **GIVEN** the 14:00 slot is free
- **WHEN** two booking requests for 14:00 are executed concurrently
- **THEN** exactly one succeeds, and the other returns a slot-taken result with alternatives

#### Scenario: Overlapping appointment of a different length
- **GIVEN** an appointment from 14:00 to 16:00
- **WHEN** a booking from 15:00 to 16:00 is attempted
- **THEN** it is rejected as slot taken

#### Scenario: Storage-level transaction conflict
- **GIVEN** the storage layer reports a transaction conflict for a booking write
- **WHEN** the booking is processed
- **THEN** no partial records remain, and the result is slot taken with alternatives

### Requirement: Booking is scoped to the resolved tenant
Availability and booking SHALL read and write only the resolved tenant's hours, resources and appointments.

#### Scenario: Other tenant's appointment does not block
- **GIVEN** tenant B has an appointment at 14:00 and tenant A has none
- **WHEN** tenant A's availability is requested
- **THEN** the 14:00 slot is offered to tenant A
