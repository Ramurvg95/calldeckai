# Architecture

Dispatch AI is a multi-tenant AI phone receptionist for local service businesses (plumbing, HVAC, electrical).
A caller phones the business, the assistant runs that trade's intake, screens for danger, books a job or captures a
lead through our backend, and the business owner reviews a structured summary in a dashboard.

This page is the overview. Each decision, with the alternatives considered, is in an [ADR](adr/README.md).

## System overview

```
 Caller ──PSTN──► Vapi (managed US number, STT/LLM/TTS)
                     │ HTTPS POST, header X-Vapi-Secret
                     ▼
 Stage 1: tunnel ─► Kestrel            Stage 2: API Gateway HTTP API ─► Lambda (.NET 10, arm64)
                     │                                    (same build, AddAWSLambdaHosting)
┌────────────────────▼─────────────────────────────────────────────────────────────┐
│ DispatchAi.Api      POST /webhooks/vapi → VapiAuth → Router                      │
│                       assistant-request → AssistantBuilder                       │
│                       tool-calls → ToolDispatcher (idempotent)                   │
│                           intake_update │ check_availability │ book │ capture_lead│
│                       end-of-call-report → ConversationIngestor (+ safety rescan) │
│                     GET /api/conversations[/{id}]  (JWT + membership)  GET /health│
├──────────────────────────────────────────────────────────────────────────────────┤
│ Application   use cases, ITenantContext, store ports (one per aggregate)         │
│ Domain        IntakeEngine, SafetyScreen, ConditionEvaluator, SlotCalculator,    │
│               UrgencyClassifier, SummaryBuilder, OutcomeDeriver   (pure, no I/O) │
│ Infrastructure DynamoDB stores + TenantScopedTable guard, Vapi DTOs, definition  │
│               loader/validator, seed command                                     │
└───────────────────────┬──────────────────────────────────────────────────────────┘
                        ▼
      DynamoDB Local (Stage 1)  →  DynamoDB on-demand, single table (Stage 2)

 workflows/ (versioned JSON: plumbing, hvac, electrical, safety-rules) — loaded at startup
 web/ (React+TS+Vite+Tailwind) ──Bearer JWT──► /api/*
```

## Principles

- **Vapi is only the voice platform.** Business data, safety rules, validation and booking logic live in the backend
  ([ADR 0004](adr/0004-assistant-per-call.md), [ADR 0009](adr/0009-assistant-tools.md)).
- **Intake is data.** Each trade is a versioned definition file run by one deterministic engine; adding a trade
  needs no orchestration code ([ADR 0015](adr/0015-trade-intake-architecture.md)).
- **Safety is platform-owned and enforced in code**, never by the prompt alone, and tenants cannot override it
  ([ADR 0016](adr/0016-safety-policy.md)).
- **Tenant identity comes only from authenticated context**: the dialled number's mapping or the user's membership,
  never from request bodies, query strings or LLM tool arguments ([ADR 0006](adr/0006-tenant-isolation.md)).
- **About $0 fixed monthly cost** until there are customers: no always-on compute, database, NAT gateway or load
  balancer ([ADR 0007](adr/0007-database-dynamodb.md), [ADR 0011](adr/0011-hosting-strategy.md)).
- **Everything is testable offline.** No automated test calls Vapi or AWS ([ADR 0013](adr/0013-testing-strategy.md)).

## Projects and the dependency rule

A modular monolith ([ADR 0001](adr/0001-modular-monolith.md)):

| Project | Responsibility | References |
|---|---|---|
| `src/DispatchAi.Api` | Host (Kestrel and Lambda), endpoints, authentication, middleware | Application, Infrastructure |
| `src/DispatchAi.Application` | Use cases by feature, `ITenantContext`, store ports | Domain |
| `src/DispatchAi.Domain` | Pure business rules; no package references | — |
| `src/DispatchAi.Infrastructure` | DynamoDB stores, Vapi DTOs, workflow loader, seed | Application, Domain |
| `tests/DispatchAi.UnitTests` | Domain and definition tests, no I/O | Domain, Application |
| `tests/DispatchAi.IntegrationTests` | `WebApplicationFactory` + DynamoDB Local; Vapi fixtures | Api, Infrastructure |
| `tests/DispatchAi.LambdaTests` | API Gateway v2 events sent to the Lambda entry point | Api |

Store ports are named per aggregate (`IScheduleStore`, `ILeadStore`, `IConversationStore`, ...), each with a reusable
contract test suite.

## A call, step by step

1. The caller dials the business's Vapi number. Vapi sends `assistant-request`.
2. The backend resolves the tenant from the phone-number mapping and returns a per-call assistant: prompt, tools and
   the shared secret in `server.headers` ([ADR 0004](adr/0004-assistant-per-call.md),
   [ADR 0010](adr/0010-prompt-structure.md)).
3. Every caller statement goes through `intake_update`. The engine merges answers, screens for danger, classifies the
   trade and category within the tenant's offerings, and returns exactly one next question.
4. On a safety trigger, the tool returns a fixed script and `endCall`; a flagged lead is created from caller ID and
   booking is refused for the rest of the call.
5. When intake completes, the next action comes from the category's booking policy: `check_availability` and
   `book_appointment` (atomic slot claims, [ADR 0008](adr/0008-scheduling.md)), `capture_lead`, or a callback handoff.
6. After the call, `end-of-call-report` stores the conversation, rescans the transcript for missed safety indicators
   and derives the outcome.
7. The business owner signs in to the dashboard and sees conversations, summaries and safety flags for their tenant
   only ([ADR 0012](adr/0012-dashboard-authentication.md)).

## Data

One DynamoDB table (`dispatch-{env}`) with `PK`/`SK` and one GSI. Tenant-owned items start with `T#{tenantId}`;
platform items (`PHONE#`, `E164#`, `USER#`, `CALL#`) map external identifiers to tenants. All tenant access goes
through `TenantScopedTable`, which rejects any key outside the current tenant before the request is sent. The access
patterns AP1–AP13 and the slot-claim model are in [ADR 0007](adr/0007-database-dynamodb.md).

## Hosting stages

| Stage | Where | AWS fixed cost |
|---|---|---|
| 1 (this change) | Local: Kestrel, Vite, DynamoDB Local, a tunnel for live calls | $0 |
| 2 (`deploy-aws-pilot`) | One Lambda behind API Gateway HTTP API, DynamoDB on-demand, Cognito, SSM, S3 + CloudFront | ≈ $0–3/mo |
| 3 | Re-evaluate Lambda, Fargate and EC2 on measured data | — |

Details: [ADR 0011](adr/0011-hosting-strategy.md). Telephony limits: [telephony.md](telephony.md).

## Further reading

- [Local development](local-development.md)
- [Telephony feature matrix](telephony.md)
- [Architecture decision records](adr/README.md)
- OpenSpec change `mvp-first-call-journey` (`openspec/changes/`): proposal, specs, design and tasks
