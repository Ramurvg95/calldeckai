# Spec Delta

## Purpose

Makes sure a business learns about calls that need fast attention (safety escalations and urgent requests) without
having to watch the dashboard, and that a failed alert is never silent.

## ADDED Requirements

### Requirement: A business has notification addresses
A business profile SHALL hold one to five notification email addresses. Each SHALL be a valid email address of at most
254 characters, and none may repeat. A profile without any SHALL still be valid; its calls are then not emailed, and the
dashboard SHALL show that no notification address is set.

#### Scenario: Invalid notification address rejected
- **WHEN** a profile is saved with the notification address "owner(at)example"
- **THEN** the save fails with an error naming the field, and nothing is stored

#### Scenario: No address configured
- **GIVEN** tenant A's profile has no notification address
- **WHEN** a call to tenant A is escalated for safety
- **THEN** no email is sent, the call is flagged "not notified: no address", and the dashboard shows that no
  notification address is set

### Requirement: Safety escalations are notified immediately
When a call is escalated for safety, the system SHALL email the business's notification addresses during the call.
Sending SHALL NOT delay or change the safety script the caller hears.

#### Scenario: Gas odour escalates
- **GIVEN** tenant A has the notification address owner@example.com
- **WHEN** a caller tells tenant A's assistant "I smell gas in the kitchen"
- **THEN** the caller hears the gas safety script, and owner@example.com receives an email marked as a safety
  escalation with the rule, the caller's callback number and a link to the call

#### Scenario: Email service down during an escalation
- **GIVEN** the email service does not answer
- **WHEN** a call is escalated for safety
- **THEN** the caller still hears the safety script within the tool's time budget, and the notification is retried
  later

### Requirement: Urgent requests are notified
When a call produces a callback request or a booking whose urgency is `urgent`, the system SHALL email the business.
Requests and bookings of urgency `soon` or `routine` SHALL NOT be emailed.

#### Scenario: Urgent booking
- **WHEN** an active-leak call with water flowing is booked for Tuesday 14:00
- **THEN** the business receives an email marked as an urgent booking with the booked time and the service address

#### Scenario: Urgent callback request
- **WHEN** a caller with an urgent problem asks for a callback
- **THEN** the business receives an email marked as an urgent callback request with the callback number

#### Scenario: Routine request not emailed
- **WHEN** a flickering-lights call (routine) is booked
- **THEN** no email is sent

### Requirement: Each notification is sent at most once and retried until sent
For one call, each kind of notification (safety escalation, urgent booking, urgent callback request) SHALL be emailed
at most once, also when the triggering tool call is delivered twice or concurrently. A notification whose sending failed
SHALL be retried at the next tool call of the same call and when the end-of-call report is processed.

#### Scenario: Duplicate deliveries send one email
- **WHEN** the escalating `intake_update` is delivered twice for the same call
- **THEN** exactly one safety email is sent

#### Scenario: Failed notification sent at the end of the call
- **GIVEN** the safety email could not be sent during the call
- **WHEN** the end-of-call report is processed and the email service answers again
- **THEN** the safety email is sent once

### Requirement: Notification status is visible on the call
The call's detail in the dashboard SHALL show, for each notification, whether it was sent (with the time) or not sent
(with the reason: no address, or delivery failed after retries).

#### Scenario: Failed notification visible
- **GIVEN** the email service failed for the whole call
- **WHEN** the owner opens the call in the dashboard
- **THEN** the call shows "Email alert not sent" with the reason

### Requirement: Notifications stay within their tenant and keep caller details out of logs
A notification SHALL be sent only to the addresses of the tenant that owns the call. Caller details in the email
(name, number, address, problem) SHALL NOT be written to logs; logs SHALL name the tenant, the call, the notification
kind and the outcome.

#### Scenario: Another tenant's addresses never used
- **GIVEN** tenants A and B each have a notification address
- **WHEN** a call to tenant A escalates
- **THEN** only tenant A's address receives the email

#### Scenario: Logs carry no caller details
- **WHEN** a safety notification is sent
- **THEN** no log line contains the caller's name, number, address or the email body

### Requirement: Notifications are testable offline
Every requirement above SHALL be verifiable without sending real email: against a fake sender, and locally by reading
the messages the local folder sender writes.

#### Scenario: No email leaves the machine in tests
- **WHEN** the full test suite runs with no email service configured
- **THEN** every notification test passes and no message is sent over the network
