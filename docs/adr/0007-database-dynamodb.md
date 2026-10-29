# ADR 0007: DynamoDB on-demand, single table

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D7, which has the full comparison
  table and access patterns.

## Context

There are no customers yet, and minimising fixed monthly cost is the top priority. The API runs on Lambda (ADR
0011). Booking correctness and tenant isolation must not be sacrificed to save money.

## Decision

Use **Amazon DynamoDB in on-demand mode** with a single table (`PK`, `SK`, one global secondary index), designed
for 13 explicit access patterns.

Double booking is prevented with **slot claims**:

- A booking writes one item per 30-minute unit in a `TransactWriteItems` call, each guarded by
  `attribute_not_exists`.
- At most one of two overlapping bookings can commit.
- The loser gets "slot taken", with alternatives offered.

Locally, DynamoDB Local is used.

## Alternatives considered

- **RDS PostgreSQL (db.t4g.micro).** About $14/month fixed (third-party price, unverified). A private database
  forces Lambda into a VPC, which then needs VPC endpoints (about $7.30/month each per AZ, verified) or a NAT
  gateway (about $33/month plus data, verified) once outbound integrations arrive. A publicly reachable database
  was rejected on security grounds. The relational model is easier for ad-hoc queries.
- **Aurora Serverless v2 with scale-to-zero.** Resuming from pause takes seconds (unverified, roughly 15 s), which
  exceeds Vapi's 7.5-second deadline. Keeping it warm costs a fixed amount.
- **Aurora DSQL.** Serverless and PostgreSQL-compatible, but it lacks features (sequences, triggers and, per
  preview reporting, foreign keys), which removes the main reason to choose SQL.

## Consequences

- About $0 fixed cost; the pilot's request cost is cents per month. There is no VPC, no connection pool and no
  database password.
- Access patterns must be designed up front, ad-hoc SQL is gone, and analytics will later need aggregates or an
  export to S3 and Athena.
- DynamoDB Local never throws `TransactionConflictException`, so that path is covered by a test double plus a
  cloud smoke test in Stage 2.
- Exit path: each storage port has a contract test suite that any future SQL implementation must pass.
