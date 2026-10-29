# Architecture overview

DispatchAI is a multi-tenant AI phone receptionist for plumbing, HVAC and electrical businesses. A caller phones
the business. A Vapi voice assistant answers, runs that trade's intake, screens for danger, and books a job or
captures a lead through this backend. The business owner then sees a structured summary in a web dashboard.

This page is the living overview. The detailed reasoning lives in the architecture decision records under
[`adr/`](adr/), and the requirements live in the OpenSpec specs under `openspec/`.

## Big picture

```
 Caller ──phone──► Vapi (managed US number; speech-to-text, LLM, text-to-speech)
                     │ HTTPS POST /webhooks/vapi   (header: X-Vapi-Secret)
                     ▼
   Stage 1: tunnel ─► Kestrel  │  Stage 2: API Gateway HTTP API ─► AWS Lambda   (same build)
                     │
 ┌───────────────────▼──────────────────────────────────────────────────────────────┐
 │ DispatchAi.Api            webhook routing, dashboard API, auth, health            │
 │ DispatchAi.Application    use cases, tenant context, storage ports (per aggregate)│
 │ DispatchAi.Domain         intake engine, safety screen, scheduling, outcome rules │
 │ DispatchAi.Infrastructure DynamoDB stores, Vapi DTOs, workflow-definition loader  │
 └───────────────────┬──────────────────────────────────────────────────────────────┘
                     ▼
        DynamoDB Local (Stage 1)  →  Amazon DynamoDB on-demand (Stage 2)

 workflows/   versioned JSON: plumbing, hvac, electrical, safety rules
 web/         React + TypeScript dashboard ──JWT──► /api/*
```

## What happens on a call

1. A caller dials the business's number, or the business's own line, forwarded to it.
2. Vapi sends `assistant-request`. The backend finds the tenant **from the dialled number's mapping** (never from
   anything the caller or the AI says), and returns an assistant built from that business's profile, enabled
   trades and the platform safety rules ([ADR 0004](adr/0004-assistant-built-per-call.md)).
3. During the call, the assistant calls the backend's tools ([ADR 0009](adr/0009-assistant-tools.md)):
   - `intake_update` returns exactly one next question for this trade, skips anything already answered, and
     escalates immediately on a safety indicator ([ADR 0015](adr/0015-data-driven-trade-intake.md),
     [ADR 0016](adr/0016-platform-safety-policy.md));
   - `check_availability` and `book_appointment` work from real availability, and slot claims make double
     booking impossible ([ADR 0008](adr/0008-internal-scheduling-slot-claims.md));
   - `capture_lead` records a callback request when no booking is made.
4. Vapi sends `end-of-call-report`. The backend stores the transcript, derives the outcome from its own records,
   and re-screens the transcript for safety issues.
5. The owner signs in to the dashboard and sees only their own tenant's calls
   ([ADR 0006](adr/0006-tenant-isolation-dynamodb.md), [ADR 0012](adr/0012-dashboard-authentication.md)).

## Layers and dependency rule

| Project | Contains | May reference |
|---|---|---|
| `DispatchAi.Domain` | Pure business rules: intake, safety, scheduling, outcomes | Nothing |
| `DispatchAi.Application` | Use cases, `ITenantContext`, storage ports | Domain |
| `DispatchAi.Infrastructure` | DynamoDB stores, Vapi payload types, definition loader | Application, Domain |
| `DispatchAi.Api` | Host (Kestrel or Lambda), endpoints, authentication | Application, Infrastructure |

The compiler enforces these boundaries ([ADR 0001](adr/0001-modular-monolith.md)). Domain rules are unit-tested
offline, with no database or web server.

## Data

There is one DynamoDB table, with keys designed for 13 known access patterns. Every tenant-owned key starts with
`T#{tenantId}`, and a guard rejects any storage request for another tenant's key
([ADR 0007](adr/0007-database-dynamodb.md)).

## Hosting stages

| Stage | Where | Fixed AWS cost | Status |
|---|---|---|---|
| 1. Local | WSL 2 Ubuntu on the developer's PC; tunnel for live calls ([ADR 0017](adr/0017-development-environment-wsl.md)) | $0 | Current |
| 2. Pilot | Lambda + API Gateway HTTP API + DynamoDB + Cognito + Parameter Store + CloudWatch | about $0–3/month (estimate) | Separate change `deploy-aws-pilot` |
| 3. Production | Lambda, ECS Fargate or EC2, chosen again from measured volume, latency and cost | to be measured | Future |

See [ADR 0011](adr/0011-staged-hosting-lambda.md) for the reasoning and [cost-assumptions.md](cost-assumptions.md) for
every price, its source and its free-tier status.

## Decision records

| ADR | Decision |
|---|---|
| [0001](adr/0001-modular-monolith.md) | Modular monolith with four projects |
| [0002](adr/0002-single-vapi-webhook.md) | One Vapi webhook, routed by message type |
| [0003](adr/0003-telephony-vapi-only.md) | Vapi-managed telephony only for the MVP |
| [0004](adr/0004-assistant-built-per-call.md) | Assistant built per call from our database |
| [0005](adr/0005-webhook-authentication.md) | Shared-secret webhook authentication, plus idempotency |
| [0006](adr/0006-tenant-isolation-dynamodb.md) | Tenant isolation in DynamoDB |
| [0007](adr/0007-database-dynamodb.md) | DynamoDB on-demand, single table |
| [0008](adr/0008-internal-scheduling-slot-claims.md) | Internal scheduling with atomic slot claims |
| [0009](adr/0009-assistant-tools.md) | The four assistant tools |
| [0010](adr/0010-prompt-structure.md) | Fixed prompt structure with safety last |
| [0011](adr/0011-staged-hosting-lambda.md) | Staged hosting: local, then Lambda, then re-evaluate |
| [0012](adr/0012-dashboard-authentication.md) | JWT bearer authentication for the dashboard |
| [0013](adr/0013-testing-strategy.md) | Testing strategy |
| [0014](adr/0014-observability.md) | Observability and log minimisation |
| [0015](adr/0015-data-driven-trade-intake.md) | Data-driven trade intake workflows |
| [0016](adr/0016-platform-safety-policy.md) | Platform-owned, deterministic safety policy |
| [0017](adr/0017-development-environment-wsl.md) | Development in WSL 2 (Ubuntu 24.04) |

Telephony capabilities and limits are covered in [telephony.md](telephony.md).
