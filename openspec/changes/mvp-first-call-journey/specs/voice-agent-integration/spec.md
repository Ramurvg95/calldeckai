# Spec Delta

## Purpose

Defines the secured boundary between the voice AI platform (Vapi) and this backend. It covers how inbound platform messages are authenticated, how each one is routed to the right tenant, how the backend answers with an assistant definition or with tool results, and how a call is ingested after it ends.

## ADDED Requirements

### Requirement: Voice webhook requests are authenticated
The voice webhook SHALL accept a request only if it carries the configured shared credential in the configured header. The comparison SHALL take constant time, and both the current and the previous credential SHALL be accepted. A request with a missing or wrong credential SHALL be rejected with 401 before its body is processed. The credential SHALL never be logged.

#### Scenario: Missing credential
- **WHEN** a request without the credential header is posted to the voice webhook
- **THEN** the response is 401 and no storage read or write occurs

#### Scenario: Wrong credential
- **WHEN** a request with an incorrect credential is posted
- **THEN** the response is 401

#### Scenario: Previous credential during rotation
- **GIVEN** the credential has been rotated and the previous value is still configured
- **WHEN** a request carries the previous value
- **THEN** the request is accepted

### Requirement: Voice webhook enforces request limits
The voice webhook SHALL:
- reject a body larger than the configured maximum (default 1 MB) with 413;
- reject malformed JSON with 400;
- apply a rate limit and return 429 when it is exceeded.

#### Scenario: Oversized body
- **WHEN** an authenticated request with a 2 MB body is posted
- **THEN** the response is 413

#### Scenario: Malformed JSON
- **WHEN** an authenticated request with invalid JSON is posted
- **THEN** the response is 400

### Requirement: Messages are routed by type
The webhook SHALL dispatch on the message type and SHALL handle `assistant-request`, `tool-calls` and `end-of-call-report`. Any other authenticated message type SHALL be acknowledged with 200 and an empty JSON object, and SHALL have no side effects. The assistant SHALL subscribe only to the server messages the backend needs.

#### Scenario: Unhandled message type
- **WHEN** an authenticated `speech-update` message is received
- **THEN** the response is 200 with `{}` and nothing is stored

### Requirement: Tenant is resolved from the dialled number
For every handled message, the system SHALL resolve the tenant from the call's provider phone-number identifier, using the active phone-number mapping. Tool arguments and values supplied by the customer SHALL NOT influence tenant resolution.

#### Scenario: Unknown phone number on assistant request
- **WHEN** an `assistant-request` arrives for a phone-number identifier with no active mapping
- **THEN** the response is an error result that makes the platform end the call
- **AND** a warning is logged without the caller's personal information

#### Scenario: Unknown phone number on tool call
- **WHEN** a `tool-calls` message arrives for an unmapped number
- **THEN** every tool call in the message receives an `error` result

### Requirement: Assistant is built from tenant configuration
On `assistant-request`, the system SHALL return an assistant definition generated from:
- the tenant's profile;
- its enabled trades and categories;
- the platform safety section, which tenant text cannot override.

Its tools SHALL point to this backend and carry the credential header. Recording SHALL be disabled.

#### Scenario: Assistant reflects tenant configuration
- **GIVEN** tenant A's profile has business name "Main Street Plumbing" and enables plumbing only
- **WHEN** an `assistant-request` arrives for tenant A's number
- **THEN** the returned instructions name "Main Street Plumbing", list plumbing services only, and contain the platform safety section
- **AND** recording is disabled

#### Scenario: Assistant request answered within the platform deadline
- **WHEN** an `assistant-request` is processed by a warm local instance
- **THEN** the server responds in under 1 second

### Requirement: Assistant instructions constrain conversation behaviour
The assistant definition SHALL:
- disclose in its greeting that the caller is speaking with an AI;
- instruct the assistant to ask one question at a time, taking each question from `intake_update`;
- prohibit promising prices, arrival times, repairs or bookings that the backend has not confirmed;
- prohibit offering technical advice or services that the tenant has not approved.

#### Scenario: Behaviour rules present
- **WHEN** an assistant definition is generated for any tenant
- **THEN** its instructions contain the AI disclosure, the one-question rule and the no-unconfirmed-promises rule

### Requirement: Tool-call responses follow the platform contract
For `tool-calls`, the system SHALL respond with HTTP 200 and a `results` array. The array SHALL contain exactly one entry for each tool call received. Each entry SHALL carry the matching `toolCallId` and either a `result` string or an `error` string, never both. An unknown tool name or invalid arguments SHALL produce an `error` entry, not an HTTP error.

#### Scenario: Two tool calls in one message
- **WHEN** a `tool-calls` message contains calls `tc1` and `tc2`
- **THEN** the response contains two results, with `toolCallId` values `tc1` and `tc2`

#### Scenario: Unknown tool name
- **WHEN** a tool call names `delete_everything`
- **THEN** its result entry contains an `error`, and the HTTP status is 200

#### Scenario: Invalid tool arguments
- **WHEN** `book_appointment` is called without a callback phone number
- **THEN** its result entry contains an `error` describing the missing field

### Requirement: Intake tool drives the conversation
The `intake_update` tool SHALL accept:
- the caller's latest statement;
- any answers extracted for known question identifiers, each optionally marked uncertain;
- an optional trade or category hint.

It SHALL return exactly one of:
- a next question, together with the remaining applicable question identifiers so the assistant can submit answers the caller already gave;
- a clarification request;
- a "not offered" result;
- a safety escalation;
- completion with the next action.

#### Scenario: Intake update returns the next question
- **GIVEN** a plumbing tenant and a new call
- **WHEN** `intake_update` is called with the statement "my ceiling is leaking"
- **THEN** the result identifies category `active_leak` and returns exactly one next question

#### Scenario: Intake update returns safety escalation
- **WHEN** `intake_update` is called with the statement "the outlet is sparking and smoking"
- **THEN** the result is the safety escalation script and contains no question

### Requirement: Tool calls are idempotent per tool-call identifier
A tool call that changes state SHALL take effect at most once per tool-call identifier, including when duplicate deliveries arrive concurrently. A repeated delivery SHALL return the original result.

#### Scenario: Duplicate booking delivery
- **GIVEN** `book_appointment` with tool-call id `tc9` already created appointment P
- **WHEN** the same message with `tc9` is delivered again
- **THEN** the response repeats the confirmation for P, and no second appointment exists

#### Scenario: Concurrent duplicate deliveries
- **WHEN** two identical `capture_lead` deliveries with tool-call id `tc5` are processed concurrently
- **THEN** exactly one lead exists, and both responses carry the same result

### Requirement: End-of-call reports are stored once
On `end-of-call-report`, the system SHALL create or update the conversation for the provider's call identifier. It SHALL store:
- the transcript;
- the start and end times and the duration;
- the reason the call ended;
- the outcome.

Repeated reports for the same call SHALL NOT create additional conversations.

#### Scenario: Report stored
- **WHEN** an end-of-call report for call `call_1` on tenant A's number is received
- **THEN** one conversation exists for tenant A, with the transcript and duration from the report

#### Scenario: Duplicate report
- **WHEN** the same report for `call_1` is received twice
- **THEN** exactly one conversation exists for `call_1`

### Requirement: Failures degrade safely
If a tool operation fails unexpectedly or exceeds its internal time budget, the system SHALL:
- return HTTP 200 with an `error` result that tells the assistant to collect a callback number;
- log the failure with the call identifier.

Safety escalation results SHALL NOT depend on storage being available.

#### Scenario: Storage unavailable during availability check
- **GIVEN** the database is unreachable
- **WHEN** `check_availability` is called
- **THEN** the HTTP status is 200, and the result contains an `error` that suggests a callback

#### Scenario: Storage unavailable during a safety trigger
- **GIVEN** the database is unreachable
- **WHEN** `intake_update` is called with a statement reporting a gas smell
- **THEN** the result still contains the gas safety escalation script
