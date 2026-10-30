# ADR 0006: Tenant isolation in DynamoDB

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D6

## Context

All tenants share one DynamoDB table (ADR 0007). A bug that reads or writes another tenant's items would leak
customer data. Tenant identity must come from authenticated context, never from a request body, query string or
LLM-generated tool arguments.

## Decision

Isolation is enforced in layers:

1. **Request binding.** `ITenantContext` is a scoped service set exactly once per request: from the JWT `sub` and the
   user's membership (dashboard), or from the phone-number mapping (Vapi). Setting it twice throws.
2. **One key builder.** Every tenant-owned key starts with `T#{tenantId}`, and the id always comes from
   `ITenantContext`. Store methods **never take a tenant id parameter**; an architecture test enforces this.
3. **A runtime guard.** All tenant-owned access goes through `TenantScopedTable`, which checks that every partition key
   in Get, Put, Update, Query and TransactWrite calls starts with the current tenant's prefix, and throws before any
   request is sent if one does not. Only `PlatformTable` touches platform items (`PHONE#`, `USER#`, `CALL#`). An
   architecture test verifies that no other class injects `IAmazonDynamoDB`.
4. **References cannot cross tenants.** References resolve through tenant-prefixed keys, so a foreign tenant's id
   resolves to "not found".

## Alternatives considered

- **IAM-enforced isolation now:** STS session tags plus a `dynamodb:LeadingKeys` condition, so IAM itself rejects a
  foreign prefix. Stronger, but adds an STS call per cold start per tenant and more design work. **Deferred** to
  production hardening as its own ADR.
- **One table per tenant.** Strong isolation, but table creation becomes part of onboarding, every query needs a
  table lookup, and per-table limits and operations grow with tenants.
- **Filtering by tenant id in each store method.** The common approach, but a single forgotten filter leaks data.
  The guard and architecture tests make the mistake impossible to ship rather than relying on review.

## Consequences

- Cross-tenant access is blocked even if a store method is written incorrectly.
- Tests cover a foreign prefix, a missing context and setting the context twice (task 2.2).
