# Spec Delta

## Purpose

Records a caller's contact details and service need when a call does not end in a booking, so the business can follow up instead of losing the job.

## ADDED Requirements

### Requirement: Lead captures contact, need, and intake summary
The system SHALL store a lead with:
- the caller's name;
- a callback phone number, normalised to E.164;
- the service address, if given;
- the trade and category;
- the urgency (`urgent`, `soon` or `routine`);
- safety flags;
- the structured intake summary;
- the originating call.

The lead SHALL be linked to a customer, matched by phone number within the tenant. Required fields SHALL follow the workflow's lead requirements.

#### Scenario: Lead stored
- **GIVEN** a completed plumbing intake classified `urgent`
- **WHEN** `capture_lead` is called with the name and phone number `(555) 555-0123`
- **THEN** a lead exists with phone `+15555550123`, urgency `urgent` and the intake summary
- **AND** the result confirms that someone will call back, without promising a time

#### Scenario: Missing callback phone and no caller ID
- **GIVEN** the call has no caller number in its metadata
- **WHEN** `capture_lead` is called without a phone number
- **THEN** no lead is stored, and the result asks for a callback number

#### Scenario: Caller ID used when no phone number is given
- **GIVEN** the call metadata contains the caller number +15555550123
- **WHEN** `capture_lead` is called without a phone number
- **THEN** the lead uses +15555550123, and the result asks the assistant to confirm it is the best number

### Requirement: Urgency comes from the intake engine
The urgency of a lead SHALL be the urgency classified by the intake engine. An urgency value supplied in tool arguments SHALL NOT override it.

#### Scenario: Model-supplied urgency ignored
- **GIVEN** an intake classified `routine`
- **WHEN** `capture_lead` is called with urgency `urgent`
- **THEN** the stored lead urgency is `routine`

### Requirement: Customers are matched per tenant
A customer SHALL be identified by normalised phone number within a tenant. When the same phone number calls two tenants, each tenant SHALL get its own independent customer record.

#### Scenario: Same caller, two businesses
- **GIVEN** a caller with phone +15555550123 is a customer of tenant A
- **WHEN** the same caller leaves a lead with tenant B
- **THEN** tenant B has its own customer record, and tenant A's record is unchanged

### Requirement: Caller-provided free text is treated as untrusted
Free-text fields in leads, intake and bookings SHALL be length-limited and stored as plain text. They SHALL never be interpreted as instructions or markup.

#### Scenario: Oversized description
- **WHEN** an issue description of 10,000 characters is submitted
- **THEN** the stored description is truncated to the configured maximum (default 2,000 characters)
