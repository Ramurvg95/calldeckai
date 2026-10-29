# ADR 0006: Tenant isolation in DynamoDB

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D6

## Context

Every business's data must be invisible to every other business. A tenant id in a request body, query string or
AI-generated tool argument must never grant access. DynamoDB has no foreign keys or row-level security.

## Decision

1. **Request binding.** `ITenantContext` is set exactly once per request:
   - for the dashboard, from the JWT `sub` claim and the user's membership;
   - for Vapi requests, from the dialled number's mapping.

   A second attempt to set it throws.
2. **One key builder.** Every tenant-owned key starts with `T#{tenantId}`, built from `ITenantContext`. Store
   methods never take a tenant id parameter.
3. **A runtime guard.** `TenantScopedTable` checks every outgoing request (Get, Put, Update, Query, TransactWrite)
   and throws if a partition key doesn't start with the current tenant's prefix. Only `PlatformTable` can touch
   the platform items (`PHONE#`, `USER#`, `CALL#`).
4. **Architecture tests.** These fail if any store method takes a tenant id, or if any class other than the two
   table wrappers uses the DynamoDB client.

## Alternatives considered

- **Filtering by tenant in application code only.** One forgotten filter leaks data.
- **A table per tenant.** Heavy to operate for hundreds of small tenants, and it runs into per-account table
  limits.
- **IAM `dynamodb:LeadingKeys` with per-tenant credentials now.** The strongest option, because IAM itself
  enforces the prefix. But it needs an STS call per tenant and more design. Deferred to production hardening.

## Consequences

- A record can only reference records of its own tenant. Another tenant's id resolves as "not found".
- Cross-tenant reads by id return 404, without revealing that the record exists.
- Tests prove the guard rejects a foreign prefix before any request is sent.
