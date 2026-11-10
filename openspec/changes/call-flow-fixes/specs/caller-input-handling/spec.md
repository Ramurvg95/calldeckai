# Spec Delta

## Purpose

Defines how the backend interprets what callers say, and what the assistant submits on their behalf, so that a turn
split in pieces or worded loosely still gives one correct record.

## ADDED Requirements

### Requirement: A call has at most one callback request
A call SHALL have at most one callback request. When `capture_lead` is called again in the same call, the system
SHALL update the call's request with the newly given details (name, callback number, address, consent to a text)
instead of storing another request. Details not given again SHALL be kept. A life-safety lead SHALL NOT be changed
this way.

#### Scenario: Request given in two pieces
- **GIVEN** a call where `capture_lead` stored a request with the name "Ram" and the caller ID
- **WHEN** `capture_lead` is called again with the phone "402 358 6295"
- **THEN** the call has one callback request, with the name "Ram" and the number +14023586295

#### Scenario: Consent given on the second call
- **GIVEN** a call whose callback request was stored without consent to a text
- **WHEN** `capture_lead` is called again with `textConfirmation: true`
- **THEN** the call still has one request, and the callback confirmation text is sent once

#### Scenario: Escalated call keeps its life-safety lead
- **GIVEN** a call escalated for safety, with its life-safety lead
- **WHEN** `capture_lead` is called
- **THEN** the life-safety lead is unchanged and the result is the safety script

### Requirement: Words instead of a phone number mean the caller ID
When a tool's phone argument contains no digits at all, the system SHALL treat it as not given and use the caller ID
when there is one. A phone argument with digits that do not form a valid number SHALL still be refused with a request
to ask the caller.

#### Scenario: "This number"
- **WHEN** `book_appointment` is called with the phone "the number which I call now" on a call with caller ID
  +14023586295
- **THEN** the booking uses +14023586295

#### Scenario: Words without caller ID
- **WHEN** `capture_lead` is called with the phone "this number" on a call without caller ID
- **THEN** the result asks for a callback number

#### Scenario: Wrong digits still refused
- **WHEN** `book_appointment` is called with the phone "402 358"
- **THEN** the result asks for the callback number again

### Requirement: A "no" is a complete answer to an open question
For a free-text question, the `ask` result SHALL tell the assistant that "no", "none" or "nothing" is a complete
answer to submit as the caller said it, without asking the caller to confirm it.

#### Scenario: Open question guidance
- **WHEN** `intake_update` asks a free-text question
- **THEN** its `say` text says that "no", "none" or "nothing" is a complete answer and must not be confirmed

### Requirement: An option named in the caller's own words is recorded
For an applicable choice question, when the caller's words in the same turn name exactly one of its options, other
than "other", the system SHALL record that option and SHALL NOT ask the question. Words naming an option appear next
to each other (small words such as "the" may sit between them, and a plural counts), and an option denied just before
("no noise", "not the ceiling") is not named.

#### Scenario: Location in the first sentence
- **WHEN** the caller's first words are "Hi, I have a leak in my kitchen ceiling."
- **THEN** the leak location is recorded as "ceiling", and the next question is not about the location

#### Scenario: Words far apart do not name an option
- **WHEN** the caller says "there is water near the heater"
- **THEN** "water heater" is not inferred

#### Scenario: A denied option is not recorded
- **WHEN** the caller says "there's no noise, just a bad smell" to an HVAC noise-or-odor intake
- **THEN** "noise" is not recorded

#### Scenario: An answer that makes the next question apply
- **WHEN** the caller says "there's a rotten-egg odor coming from the furnace"
- **THEN** "odor" and then "rotten egg" are recorded, and the call is escalated for a gas odor

#### Scenario: Two options named
- **WHEN** the caller says "the toilet is leaking onto the floor"
- **THEN** no location is inferred and the location question is asked

### Requirement: Tool results give the next steps, including the text question
When `intake_update` returns `complete`, and when `check_availability` returns times, the result SHALL include a
`say` text naming the next steps: the details to collect, asking whether the caller wants a text confirmation, and
calling the booking or callback tool once.

#### Scenario: Times offered
- **WHEN** `check_availability` returns times
- **THEN** its `say` text tells the assistant to collect the name, the address with its postal code and the callback
  number, to ask about a text confirmation, and then to call `book_appointment` once

#### Scenario: Callback next
- **WHEN** `intake_update` returns `complete` with next step `capture_lead`
- **THEN** its `say` text tells the assistant to take the name and callback number, to ask about a text
  confirmation, and then to call `capture_lead`

### Requirement: An unavailable calendar provider is reported clearly
When a business's calendar connection names a provider that the API is not configured for, the system SHALL refuse
bookings as for any unreachable calendar, and SHALL log an error naming the provider and the setting that enables
it. Because this is the API's configuration and not the business's access, the connection SHALL NOT be marked as
needing reconnection: once the API runs with the provider again, bookings work without reconnecting.

#### Scenario: Fake connection without the fake provider
- **GIVEN** the business has a connection to the "fake" calendar and the API runs without `Calendar:Provider=fake`
- **WHEN** `check_availability` is called
- **THEN** the caller is offered a callback, the log names the provider "fake" and the setting `Calendar:Provider`,
  and the connection is still shown as connected

#### Scenario: Provider configured again
- **GIVEN** the situation above
- **WHEN** the API is started with `Calendar:Provider=fake` and `check_availability` is called
- **THEN** times are offered from the fake calendar
