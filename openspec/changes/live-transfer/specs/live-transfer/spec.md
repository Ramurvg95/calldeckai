# Spec Delta

## Purpose

Connects a caller who asks for a person to the business, only when the backend's rules allow it, and makes sure a
transfer that cannot happen or is not answered still leaves the business a callback.

## ADDED Requirements

### Requirement: The backend decides whether a transfer is possible
When the assistant calls `transfer_to_person`, the backend SHALL transfer the call only if all of these hold: the
tenant has a transfer number configured; the current local time is within the tenant's transfer hours (its opening
hours unless configured otherwise); the call is not escalated for safety; and the call has had no earlier transfer
attempt. Tool arguments SHALL NOT supply or change the destination number.

#### Scenario: Transfer during business hours
- **GIVEN** tenant A has transfer number +12175550199 and it is Tuesday 10:00 local time, within opening hours
- **WHEN** a caller asks for a person and the assistant calls `transfer_to_person`
- **THEN** the call is transferred to +12175550199

#### Scenario: Outside transfer hours
- **GIVEN** it is Sunday and tenant A is closed
- **WHEN** `transfer_to_person` is called
- **THEN** no transfer is made, and the result tells the assistant that nobody is available now and to offer a callback

#### Scenario: No transfer number configured
- **WHEN** `transfer_to_person` is called for a tenant without a transfer number
- **THEN** no transfer is made and the result offers a callback

#### Scenario: Safety-escalated call is not transferred
- **GIVEN** a call escalated for `gas_odor`
- **WHEN** `transfer_to_person` is called
- **THEN** no transfer is made and the result is the escalation script

#### Scenario: Destination in tool arguments ignored
- **WHEN** `transfer_to_person` is called with an argument naming +19995550000
- **THEN** the call is transferred only to the tenant's configured number, or not at all

### Requirement: A transfer always leaves a callback behind
Before a transfer is made, the system SHALL store a callback lead for the call with what is known (caller number,
intake summary if any, "transfer requested") and SHALL send the business's urgent alert for a transfer request. A
transfer that is refused SHALL also leave such a lead if the caller agrees to a callback.

#### Scenario: Transfer not answered
- **GIVEN** a transfer was made to tenant A's number
- **WHEN** nobody answers and the call ends
- **THEN** a callback lead flagged "transfer requested" exists for the call, and the call record shows the transfer
  as not completed

### Requirement: Transfers happen at most once per call and are recorded
A call SHALL have at most one transfer attempt, also when the tool call is delivered twice. The call record SHALL show
whether a transfer was requested, made, refused (with the reason) or not answered, and the dashboard SHALL show it.

#### Scenario: Duplicate delivery transfers once
- **WHEN** the same `transfer_to_person` delivery arrives twice
- **THEN** one transfer instruction is sent to the voice platform

#### Scenario: Dashboard shows the transfer
- **WHEN** the owner opens a call that was transferred
- **THEN** the call shows "Transferred to a person" with the time

### Requirement: Transfer failures fall back to a callback within the time budget
If the voice platform does not accept the transfer instruction within the tool's time budget, the result SHALL tell the
assistant to apologise and offer a callback.

#### Scenario: Voice platform refuses the transfer
- **WHEN** the transfer instruction fails
- **THEN** the tool answers with HTTP 200 and an error suggesting a callback, within the budget
