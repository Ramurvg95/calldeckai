# Spec Delta

## Purpose

Gives a caller written confirmation of what the business agreed to on the phone, with their consent, without the AI
model writing or promising anything.

## ADDED Requirements

### Requirement: The caller is texted only with consent
A confirmation text SHALL be sent only if the caller agreed during the call (the tool call carries
`textConfirmation: true`) and the call has a callback number in E.164 form. Without consent, or with a number that
cannot receive texts, nothing SHALL be sent and the booking or callback request SHALL be unaffected.

#### Scenario: Caller agrees to a text
- **GIVEN** a caller agreed to a text confirmation
- **WHEN** `book_appointment` confirms Tuesday 14:00
- **THEN** one text is sent to the caller's callback number

#### Scenario: Caller declines
- **WHEN** `book_appointment` confirms a booking with `textConfirmation` false or absent
- **THEN** no text is sent

### Requirement: The message is fixed by the backend
The text SHALL be composed by the backend from stored facts: the business name, the confirmed time in the business's
time zone and the service address (for a booking), or that the team will call back (for a callback request, with no
promised time), the business's phone number, and opt-out wording. It SHALL NOT contain model-written text, prices,
arrival promises, or the intake details.

#### Scenario: Booking confirmation text
- **WHEN** a booking for Tuesday, November 10 at 2 PM at "1 Main Street, Springfield 62701" is confirmed with consent
- **THEN** the text names the business, "Tuesday, November 10 at 2 PM", the address, the business's number, and how to
  opt out

#### Scenario: Callback confirmation text
- **WHEN** a callback request is stored with consent
- **THEN** the text says the team will call back and contains no callback time

### Requirement: Confirmations are sent at most once and their status is visible
For one call, each confirmation kind SHALL be sent at most once, also for duplicate or concurrent deliveries; a failed
send SHALL be retried at the call's later tool calls and at the end-of-call report; the call's detail SHALL show
whether the confirmation was sent, declined, or failed.

#### Scenario: Duplicate delivery sends one text
- **WHEN** the same `book_appointment` delivery with consent arrives twice
- **THEN** one text is sent

#### Scenario: Text service down
- **GIVEN** the text service does not answer
- **WHEN** a booking with consent is confirmed
- **THEN** the caller still hears the booking confirmation within the tool's time budget, and the text is retried later

### Requirement: Opted-out numbers are never texted
A number that replied STOP (or another standard opt-out keyword) SHALL NOT receive further texts from the platform.

#### Scenario: Opted-out caller
- **GIVEN** +15555550123 opted out
- **WHEN** that caller books again and agrees to a text
- **THEN** no text is sent and the call shows "not sent: opted out"

### Requirement: Caller details stay out of logs, and tests send nothing
Logs SHALL NOT contain the message body or the caller's number unmasked. Every requirement above SHALL be testable
without sending a real text.

#### Scenario: No text leaves the machine in tests
- **WHEN** the full test suite runs with no text service configured
- **THEN** every confirmation test passes and nothing is sent over the network
