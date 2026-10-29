# ADR 0001: Modular monolith with four projects

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D1

## Context

One developer is building an early product with no customers yet. The code must keep these concerns separate:
endpoints and webhooks, use cases, business rules, and integrations such as storage and Vapi. It must also be
testable offline and cheap to run.

## Decision

Ship one deployable ASP.NET Core application built from four projects:

- `Api`: host, endpoints, authentication.
- `Application`: use cases and storage ports, organised in feature folders.
- `Domain`: pure business rules, with no package references.
- `Infrastructure`: DynamoDB, Vapi payload types, the definition loader.

The dependencies run `Api → Application → Domain` and `Infrastructure → Application + Domain`.

## Alternatives considered

- **A single project with folders.** Simpler, but nothing stops an endpoint from reaching straight into storage
  code, and the layers erode over time.
- **One project per feature (vertical slices).** Too much ceremony for the current size.
- **Microservices.** These bring network calls, distributed failures and per-service deployment for no benefit at
  this scale. Excluded by the project's principles.

## Consequences

- The compiler enforces the layering: Domain code can't use HTTP or DynamoDB.
- There is one build artifact, deployed as one Lambda function in Stage 2.
- Clear boundaries make extracting a module later possible, should measured load ever justify it.
