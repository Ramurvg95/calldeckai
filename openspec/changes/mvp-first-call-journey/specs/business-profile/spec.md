# Spec Delta

## Purpose

Holds each business's approved information and maps the business's phone number to it, so the AI receptionist speaks only from approved facts. The information includes identity, time zone, hours, service area, enabled trades and approved guidance.

## ADDED Requirements

### Requirement: Business profile contains approved information
Each tenant SHALL have one business profile containing:
- business name;
- IANA time zone;
- weekly business hours;
- service-area description and serviced postal codes;
- assistant greeting;
- approved non-emergency guidance text;
- additional instructions, limited in length.

#### Scenario: Profile with an invalid time zone is rejected
- **WHEN** a profile is saved with time zone `Mars/Olympus`
- **THEN** the save fails with a validation error naming the time zone field

#### Scenario: Business hours with end before start are rejected
- **WHEN** a day's hours are saved as opening 17:00 and closing 08:00
- **THEN** the save fails with a validation error

#### Scenario: Over-long additional instructions are rejected
- **WHEN** additional instructions longer than the configured maximum (default 1,000 characters) are saved
- **THEN** the save fails with a validation error

### Requirement: Business enables one or more supported trades
A profile SHALL enable at least one supported trade (`plumbing`, `hvac`, `electrical`). The assistant SHALL NOT offer services for trades or categories the tenant has not enabled.

#### Scenario: Profile with no trade is rejected
- **WHEN** a profile is saved with an empty trade list
- **THEN** the save fails with a validation error

#### Scenario: Unknown trade is rejected
- **WHEN** a profile is saved with trade `roofing`
- **THEN** the save fails because `roofing` has no platform workflow definition

### Requirement: Phone numbers map uniquely to one tenant
A voice phone number SHALL be recorded with:
- its E.164 number;
- the provider name;
- the provider's identifier for the number.

It SHALL map to exactly one tenant. The same provider identifier or E.164 number SHALL NOT be active for two tenants.

#### Scenario: Duplicate phone number assignment is rejected
- **GIVEN** number +15555550100 is active for tenant A
- **WHEN** the same number is assigned to tenant B
- **THEN** the assignment fails and tenant A's mapping is unchanged

#### Scenario: Deactivated number no longer routes
- **GIVEN** a phone number mapping for tenant A is deactivated
- **WHEN** a voice request arrives for that number
- **THEN** the request is treated as an unknown number

### Requirement: Demo business can be configured from a seed file
The system SHALL provide a development command that creates or updates the following from a version-controlled seed file containing no secrets:
- a tenant and its profile;
- enabled trades and the tenant's trade configuration;
- a phone-number mapping;
- a dashboard user membership.

Running it twice SHALL NOT create duplicates.

#### Scenario: Seed is idempotent
- **GIVEN** the seed command has already run
- **WHEN** it runs again with the same file
- **THEN** exactly one demo tenant, profile and phone mapping exist
