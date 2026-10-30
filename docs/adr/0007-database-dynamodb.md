# ADR 0007: Database is DynamoDB (on-demand, single table)

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D7 (contains the full comparison table and the access patterns AP1–AP13)

## Context

There are no customers yet, so fixed monthly cost matters more than anything else, but not at the expense of
security or booking correctness. Compute runs on Lambda (ADR 0011). Every MVP access pattern is a known key or
range lookup, and double booking must be impossible even under concurrent requests.

## Decision

Amazon DynamoDB, on-demand billing, one table `dispatch-{env}` with `PK`, `SK` and one GSI (`GSI1PK`, `GSI1SK`).
PITR is enabled in Stage 2; TTL removes idempotency items after 30 days. DynamoDB Local is used for development and
tests. The access patterns are designed up front (AP1–AP13 in the design).

Double booking is prevented with slot claims: a booking claims each granularity unit it covers (`UNIT#{utcStart}`)
with `attribute_not_exists` inside one `TransactWriteItems`. At most one of two overlapping bookings commits; the
other's `TransactionCanceledException` (`ConditionalCheckFailed` or `TransactionConflict`) maps to *slot taken*.

## Alternatives considered

- **RDS PostgreSQL (db.t4g.micro, Single-AZ).** Easy, flexible modelling and plain SQL analytics. Rejected because:
  - about **$14/mo** fixed cost at zero traffic (instance ≈ $11.7/mo from third-party sources plus storage);
  - a private database forces Lambda into a VPC, which then needs interface endpoints (≈ $7.3/mo each per AZ) or a
    NAT gateway (≈ $33/mo) to reach SSM and Cognito; a public database would need a security group open to the
    internet, **rejected for security**;
  - connection storms under concurrency, eventually needing RDS Proxy.
- **Aurora Serverless v2 with scale-to-zero.** Resuming from pause takes seconds (about 15 s, unverified), which
  exceeds the 7.5 s `assistant-request` deadline; keeping it warm costs a fixed amount.
- **Aurora DSQL.** Serverless and PostgreSQL-compatible, but its unsupported features include sequences, triggers and
  (per 2024 preview reporting) foreign keys, losing the relational benefits that motivated SQL.

## Consequences

- Fixed cost ≈ $0; request cost at pilot volume ≈ $0.03/mo.
- We give up ad-hoc SQL, easy analytics and relational familiarity. Mitigations: per-aggregate store ports with
  reusable contract test suites (a future SQL implementation runs the same tests), and DynamoDB export to S3 plus
  Athena for analytics later.
- Items are limited to 400 KB; transcripts are gzip-compressed and truncated above 350 KB.
- DynamoDB Local never throws `TransactionConflictException`, so that path is covered with a test double (ADR 0013).
- **Revisit in Stage 3** if reporting needs or access patterns stop fitting keys.
