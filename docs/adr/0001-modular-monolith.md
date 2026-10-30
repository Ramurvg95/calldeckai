# ADR 0001: Modular monolith with four projects

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D1 (change `mvp-first-call-journey`)

## Context

The backend is built by one intermediate developer, has no customers yet and must run both on a laptop and in AWS
Lambda. The business rules (intake, safety, scheduling) must be testable offline and kept apart from HTTP, Vapi and
DynamoDB details.

## Decision

One deployable ASP.NET Core application, split into four projects:

| Project | Holds | May reference |
|---|---|---|
| `DispatchAi.Api` | Host (Kestrel and Lambda), endpoints, authentication, middleware | Application, Infrastructure |
| `DispatchAi.Application` | Use cases by feature, `ITenantContext`, store ports (one per aggregate) | Domain |
| `DispatchAi.Domain` | Pure rules: intake, safety, scheduling, outcome. **No package references.** | nothing |
| `DispatchAi.Infrastructure` | DynamoDB stores, Vapi DTOs, workflow loader, seed command | Application, Domain |

Store ports are named per aggregate (`IScheduleStore`, `ILeadStore`, ...), not a generic `IRepository<T>`. The Lambda
hosting adapter is referenced only by `Api`.

## Alternatives considered

- **A single project.** Simplest to start, but nothing stops a domain rule from calling DynamoDB or Vapi code
  directly, so layering would depend on discipline alone.
- **One project per vertical slice** (bookings, leads, intake...). More isolation, but too much ceremony and
  cross-project plumbing at this size.
- **Microservices.** Excluded by the project constraints: more hosting cost, more deployment work and distributed
  failures with no benefit at pilot scale.

## Consequences

- The compiler enforces the dependency rule; architecture tests (task 2.3) add the rules it cannot express.
- Everything ships as one Lambda function, which keeps fixed cost at zero (ADR 0011).
- Splitting a module out later is possible because each feature talks to others only through Application ports.
