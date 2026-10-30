# Spec Delta

## Purpose

Defines how every request and every business-owned record is bound to exactly one tenant (a business customer), and guarantees that no tenant can read or change another tenant's data.

## ADDED Requirements

### Requirement: Business-owned records belong to a tenant
Every business-owned record SHALL be stored under exactly one tenant. This covers the profile, trade configuration, phone mapping, customer, lead, appointment, intake session and conversation. The persistence layer SHALL refuse to read or write a tenant-owned record when no tenant context is established.

#### Scenario: Write without tenant context is refused
- **GIVEN** no tenant context is established
- **WHEN** the system attempts to persist a lead
- **THEN** the write fails before reaching storage and nothing is stored

#### Scenario: Storage request for a different tenant is refused
- **GIVEN** the tenant context is tenant A
- **WHEN** code issues a storage request whose key belongs to tenant B
- **THEN** the request is rejected before reaching storage

### Requirement: Cross-tenant references cannot be resolved
A record SHALL only reference records of its own tenant. A reference to another tenant's record identifier SHALL be treated as not found, and no record SHALL be created that links two tenants.

#### Scenario: Booking with another tenant's customer id
- **GIVEN** tenant A's context and customer C1 owned by tenant B
- **WHEN** an operation attempts to attach C1 to a tenant A appointment
- **THEN** the operation fails as not found and no appointment is stored

### Requirement: Tenant is resolved only from trusted context
The system SHALL determine the tenant for a request only from trusted context:
- an authenticated user's active membership; or
- the dialled phone-number mapping on an authenticated voice-platform request.

A tenant identifier supplied in a request body, query string or tool argument SHALL NOT grant access.

#### Scenario: Tenant id in query string is ignored
- **GIVEN** a user who is a member of tenant A only
- **WHEN** the user requests conversations with `?tenantId=<tenant B>`
- **THEN** only tenant A's conversations are returned

#### Scenario: Tenant id in tool arguments is ignored
- **GIVEN** an authenticated voice tool call for a phone number mapped to tenant A
- **WHEN** the tool arguments contain `"tenantId": "<tenant B>"`
- **THEN** the operation executes for tenant A only

### Requirement: Users access tenants through memberships
A dashboard user SHALL be able to access a tenant only through an active membership that links the user to that tenant. A user with no active membership SHALL receive no tenant data.

#### Scenario: User without membership is refused
- **GIVEN** an authenticated user with no membership
- **WHEN** the user requests the conversation list
- **THEN** the response is 403 Forbidden

#### Scenario: User with membership is scoped to that tenant
- **GIVEN** a user with an active membership in tenant A
- **WHEN** the user requests the conversation list
- **THEN** the response contains tenant A's conversations only

### Requirement: Cross-tenant reads by identifier return not found
When a user requests a specific record by identifier and that record belongs to another tenant, the system SHALL respond as if the record does not exist. The response SHALL NOT reveal that the record exists.

#### Scenario: Direct identifier access to another tenant's conversation
- **GIVEN** a user in tenant A and conversation X owned by tenant B
- **WHEN** the user requests conversation X by its identifier
- **THEN** the response is 404 Not Found
