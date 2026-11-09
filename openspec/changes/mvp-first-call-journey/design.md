# Design: MVP first call journey

## Context

The motivation is in proposal.md (Why), and the requirements are in `specs/`. This document explains how we will meet them.

### Current state (inspected 2026-10-27)

- The repository contains one commit (a README and a .NET `.gitignore`). There is no application code yet.
- OpenSpec 1.15.0 is installed, with the `spec-driven` schema.
- .NET SDK 10.0.203 and Node 24.16 / npm 11.13 are installed.
- Docker, Java, PostgreSQL, the AWS CLI and the CDK CLI are **not** installed.
- **Revision 2 (2026-10-27).** The owner changed priorities: minimal fixed cost, Lambda for the pilot, Vapi only (no Twilio), and a separate intake workflow for plumbing, HVAC and electrical. This revision replaces the earlier PostgreSQL/EF Core and Fargate recommendations.

### Where the inputs disagree, and how this design resolves it

| Source says | This design does | Why |
|---|---|---|
| Azure Functions, Cosmos DB, Key Vault and Static Web Apps (Gemini design) | AWS Lambda, DynamoDB and SSM Parameter Store | The owner's constraint is AWS. D7 and D11 explain the choices. |
| The layout note says ".NET 8 Azure Functions" | .NET 10 ASP.NET Core, hosted on Lambda | .NET 8 support ends on 2026-11-10. |
| A Twilio voice webhook returning TwiML | No TwiML and no Twilio | A Vapi-managed number covers inbound calls (D3). |
| An SMS webhook that calls an LLM directly | Deferred | SMS needs an external provider (D3). |
| A Python FastAPI + Redis workflow engine (deck) | A C# deterministic intake engine, with no Redis | The owner's stack. Intake state is stored in DynamoDB. |
| The deck demo AI says "Shut off your main valve now" | Only tenant-approved guidance, plus platform safety scripts | Avoids giving unapproved technical advice (D16). |
| The earlier draft of this design used PostgreSQL, EF Core and Fargate | DynamoDB and Lambda | The owner's new cost and hosting priorities (D7, D11). |

## Goals / Non-Goals

**Goals:**

- One real call works end to end, for each trade, against a local API reached through a tunnel. This needs no AWS resources.
- The pilot on AWS has **about $0 in fixed monthly cost**: it uses no always-on compute, database, NAT gateway or load balancer.
- Intake workflows are data. Adding a trade means adding a definition file and tests. No change to orchestration code is needed.
- Safety handling is deterministic and enforced by the backend. The prompt alone is never relied on.
- Every rule can be tested offline. Integration tests run against DynamoDB Local.
- Each decision records the alternatives considered, so the owner can follow and maintain it.

**Non-Goals (design level):**

- High availability beyond what Lambda and DynamoDB provide by default; multiple regions.
- Per-tenant IAM credentials (`dynamodb:LeadingKeys`). These are deferred to production hardening (D6).
- Queues (SQS) or event-driven processing. Nothing in the MVP needs asynchronous work.
- A generic repository or CQRS framework. Each store port belongs to one aggregate.
- An AI-generated diagnosis of any kind.

## Architecture overview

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

### Repository layout

```
dispatch-ai/
├── DispatchAi.slnx, Directory.Build.props, Directory.Packages.props, .editorconfig
├── src/
│   ├── DispatchAi.Api/              # host (Kestrel + Lambda), endpoints, auth, middleware
│   ├── DispatchAi.Application/      # use cases by feature; store ports
│   ├── DispatchAi.Domain/           # pure rules: intake, safety, scheduling, outcome
│   └── DispatchAi.Infrastructure/   # DynamoDB stores, Vapi DTOs, workflow loader, seed
├── workflows/
│   ├── trades/plumbing.v1.json, hvac.v1.json, electrical.v1.json
│   ├── safety-rules.v1.json
│   └── schema/*.schema.json         # JSON Schema for definitions (editor validation)
├── tests/
│   ├── DispatchAi.UnitTests/        # domain + definitions, no I/O
│   ├── DispatchAi.IntegrationTests/ # WebApplicationFactory + DynamoDB Local; Fixtures/vapi/*.json
│   └── DispatchAi.LambdaTests/      # API Gateway v2 events → Lambda entry point, offline
├── web/
├── seed/demo-tenant.json
├── docs/ (architecture.md, adr/, local-development.md, cost-assumptions.md,
│          telephony.md, safety-policy.md, manual-e2e-test.md, api.md)
└── openspec/
```

**Dependency rule:**

- `Api → Application → Domain`, and `Infrastructure → Application + Domain`.
- `Domain` has no package references.
- The store **ports** live in Application and are named per aggregate, for example `IScheduleStore.TryBookAsync`, `ILeadStore` and `IConversationStore`. They are deliberately not a generic `IRepository<T>`.
- Each port has a reusable contract test suite. If we later move to a relational database, we write new Infrastructure classes and run the same suites against them (D7, "Exit path").

## Decisions

### D1. Modular monolith with four projects (unchanged)

The four projects are Api, Application, Domain and Infrastructure, with feature folders inside Application.

**Alternatives considered:**

- *A single project.* This gives no enforced layering.
- *One project per vertical slice.* This is too much ceremony at this size.
- *Microservices.* Excluded.

The project boundaries enforce the separation the owner asked for. The Lambda hosting adapter is added only in `Api`.

### D2. A single Vapi webhook routed by `message.type` (unchanged)

`POST /webhooks/vapi` reads `message.type`, deserialises the body into a typed DTO for that type, and dispatches it.

**Verified 2026-10-27** (docs.vapi.ai/server-url/events and /tools/custom-tools):

- Only `assistant-request`, `tool-calls`, `transfer-destination-request` and `knowledge-base-request` expect a response.
- `assistant-request` must complete within 7.5 s end to end, and Vapi recommends staying under about 6 s.
- A tool response is HTTP 200 with `{ "results": [ { "toolCallId", "result" | "error" } ] }`. The values are flat strings.
- `end-of-call-report` carries `endedReason`, `call` and `artifact`.

**Verified 2026-10-30 from real calls** (task 6.4). Test calls to the Vapi number were captured; the sanitised
payloads are in `tests/DispatchAi.IntegrationTests/Fixtures/vapi/` (`default-server-messages/`: no `serverMessages`
list; `tool-call-and-end-call/`: one tool call, then `endCall`; `tool-timeout/`: a tool reply held past Vapi's
timeout). `scripts/vapi-fixtures/sanitize.ts` makes them and
`scripts/vapi-fixtures/check-pii.sh` must pass before any fixture is committed.

- **Field paths.** Call id: `message.call.id`. Phone-number id: `message.call.phoneNumberId`, and the same value in
  `message.phoneNumber.id`; it equals the number's id in the Vapi dashboard (the seed's `providerNumberId`). Caller:
  `message.customer.number` (E.164), also `message.call.customer.number`. Inbound calls have
  `message.call.type = "inboundPhoneCall"`. Every message type carries `call`, `phoneNumber` and `customer`.
- **Tool arguments.** In the `tool-calls` message, `function.arguments` is a JSON **object**. Vapi sends the calls three
  times: `toolCallList[]` and `toolCalls[]` (`{id, type, function: {name, arguments}}`) and `toolWithToolCallList[]`
  (the tool definition plus `toolCall`). The handler reads `toolCallList`. In `end-of-call-report`,
  `artifact.messages[]` has `role: "tool_calls"` entries whose `arguments` is a JSON **string**, followed by
  `role: "tool_call_result"` entries (`{name, result, toolCallId}`); anything reading the transcript must handle both
  encodings.
- **Tool response.** `{ "results": [ { "toolCallId", "result" } ] }` with HTTP 200 worked: the assistant read the result
  aloud. The test tool's round trip (Vapi to our API and back, through the tunnel) was about 1 s.
- **`endCall`.** `{ "type": "endCall" }` in `model.tools` works. Vapi handles it itself and sends **no** `tool-calls`
  message for it; the call then ends with `endedReason: "assistant-ended-call"` (the caller hanging up gives
  `"customer-ended-call"`). The model only uses it when the prompt says so explicitly.
- **`serverMessages`.** Honoured. With `["tool-calls", "status-update", "end-of-call-report"]` Vapi sent only those
  (one call: 5 requests). Without the list it also sent `assistant.started` and a `speech-update` and
  `conversation-update` for every turn (one 35-second call: 27 requests).
- **`server.headers` on a tool works, and Vapi echoes it back.** Vapi sends the tool's headers (our webhook secret) in
  plain text inside `message.assistant` of every later message and in `message.toolWithToolCallList[]`. It masks the
  value only in `message.call.assistant`. So **raw webhook bodies must never be logged or stored**; ingestion keeps
  only the transcript fields (`artifact.messages`, `artifact.transcript`), which do not contain it. Vapi credentials
  (the org-level Bearer credential used by the phone number, `server.credentialId`) may avoid the echo; whether a
  transient tool's `server` accepts `credentialId` is unverified and is decided in task 7.x.
- **Recording.** `artifactPlan.recordingEnabled: false` was respected: the report has no recording URL
  (`artifact.recording: { "mono": {} }`).
- **Other sensitive data in payloads.** The raw SIP message (`call.phoneCallProviderDetails`), carrier call ids,
  presigned log and packet-capture URLs, and `call.monitor.listenUrl`/`controlUrl` (which can listen to or control a
  live call). Another reason never to log or store bodies.
- **Tool timeout: 20 s, no retry** (measured on a call with the test tool's reply held for 60 s). Vapi dropped the
  request 19.1 s after our API received it and recorded the tool result as "Your server rejected `tool-calls`
  webhook. Error: timeout of 20000ms exceeded"; it sent the request once only. The model receives that text as the
  tool's result and carries on (it apologised and offered the test line's fallback). Neither the payloads (Vapi adds no
  `timeoutSeconds` to the echoed tool) nor the documentation (checked 2026-10-30) state it for `function` tools. Our
  internal tool budget of 4 s with a callback fallback (D11) stays far inside it, so the model never sees Vapi's
  error text, and the warm p95 target is 300 ms (D15).
- **Declining a call.** An `assistant-request` answered with `{ "error": "<text>" }` is documented as "an error
  message to be spoken to the caller" (server-events page, checked 2026-10-30); the page does not say whether Vapi then
  ends the call (unverified). The backend uses it for an unknown or deactivated number (task 6.6).
- **Hanging up without the model.** `endCallPhrases` (assistant): "phrases that, if spoken by the assistant, will
  trigger the call to be hung up. Case insensitive." (assistants/create reference, checked 2026-11-02). The model did
  not always use `endCall` on real calls, so the assistant also has `endCallPhrases: ["goodbye"]`.
- **Silence.** Without `silenceTimeoutSeconds`, Vapi ended a call with no caller speech after about 30 s
  (`endedReason: "silence-timed-out"`). The production assistant must not keep the caller waiting silently that long.

The transient assistant subscribes only to the `serverMessages` the backend uses. This avoids paying for Lambda invocations on informational events we would ignore.

### D3. Telephony: Vapi only for the MVP

**Choice:** Use the account's free Vapi-managed US number for inbound calls. Twilio, TwiML and Twilio webhooks are not used. Phone numbers are stored with `provider` and `providerNumberId`, so importing numbers later needs no schema change.

**Inside the application:**

- Telephony and messaging sit behind ports, for example `IVoicePlatformAdapter` (Vapi DTO mapping and assistant rendering).
- A future `IMessagingProvider` will be added with the SMS change. It does **not** exist in this change.

**Verified 2026-10-27** (docs.vapi.ai/phone-calling and vapi.ai/pricing):

- "You get one free Vapi number, which you can request without adding a payment method."
- Free numbers "use US area codes, and only inbound calls are supported."
- Outbound, international and custom use require importing a number from Twilio, Telnyx, DIDWW or a SIP trunk.
- Pricing: hosting is $0.05/min, provider costs (STT, LLM, TTS) are passed through without markup, and Vapi telephony is free.
- The base plan includes 1 number and 4 concurrent calls. Extra lines are $10/line/month. New accounts get $5 in credit.

**A free number does not mean free calls.** Every minute costs the $0.05 platform fee plus provider costs. The deck estimates about $0.09/min in total; we will confirm this from real bills during M9.

| Feature | Vapi alone? | Notes |
|---|---|---|
| Inbound calls on 1 US number | **Yes** (verified) | This is the MVP. |
| Tool calling and server webhooks | **Yes** (verified) | |
| A business forwarding its existing line to our number | **Yes** | Set up at the business's own carrier; nothing to build. |
| More than 1 number (more pilot tenants) | Depends on the plan, or needs an imported number | The pricing page lists numbers per plan. Earlier community posts said 10; the official page now says 1. **Re-check before onboarding a second tenant.** |
| Outbound calls (callbacks) | **No.** Needs an imported provider number (verified) | Deferred. |
| SMS (confirmations, follow-up) | Not documented for Vapi numbers (unverified) | Assume a provider is needed, plus A2P 10DLC registration. Deferred. |
| Porting a business's existing number | Not offered by Vapi (unverified) | Forwarding avoids porting. Deferred. |
| Live transfer to an on-call technician | Unverified for free numbers | Deferred. The MVP uses a flagged callback lead instead. |

**Later comparison:** When SMS or customer-owned numbers are needed, a separate change will compare Twilio, Telnyx and the other providers Vapi supports. It will cover number rental, per-minute and per-message charges, carrier and 10DLC fees, and AI usage.

### D4. The assistant is built per call through `assistant-request` (unchanged in principle)

The assistant is transient and rendered from our database on every call. Its tools carry `server.headers` with the shared secret.

**Why the header is needed (verified 2026-10-27):** Vapi attaches org credentials only to server URLs that come from saved org configuration.

**What changes in this revision:**

- The prompt now lists only the tenant's enabled trades and categories.
- It requires the assistant to use `intake_update` for every question.
- It embeds the platform safety section, which is a fixed block positioned after any tenant text (D16).

**Alternative considered:** one saved assistant per tenant or per trade, or Vapi's visual Workflows. In both cases business logic would live inside Vapi, and we would need sync code to keep it current.

### D5. Webhook authentication (unchanged)

- The secret is sent in the `X-Vapi-Secret` header.
- It is compared in constant time, and both the current and the previous secret are accepted.
- Replays are made harmless by idempotency keys: the tool-call id and the provider call id.

**Where the secret is stored:**

- **Stage 1:** .NET User Secrets.
- **Stage 2:** an **SSM Parameter Store SecureString**, read once at cold start and cached for the life of the Lambda instance.

**Why Parameter Store over Secrets Manager:** a single static secret does not need rotation automation. Secrets Manager costs $0.40 per secret per month; standard Parameter Store parameters have no charge. (Prices are from memory and **unverified**. They are recorded in the cost document as items to verify.)

### D6. Tenant isolation in DynamoDB

1. **Request binding.** `ITenantContext` is a scoped service that is set exactly once per request.
   - For dashboard requests, it is set from the JWT `sub` claim and the user's membership.
   - For Vapi requests, it is set from the phone-number mapping.

   A second attempt to set it throws.
2. **One key builder.** Every tenant-owned key starts with `T#{tenantId}`, and the tenant id always comes from `ITenantContext`. Store methods **never take a tenant id parameter**; an architecture test enforces this.
3. **A runtime guard.** All tenant-owned access goes through `TenantScopedTable`. Before any request reaches DynamoDB, it checks that every partition key (in Get, Put, Update, Query and TransactWrite calls) starts with the current tenant's prefix, and it throws if one does not. Only `PlatformTable` can touch the platform items (`PHONE#`, `USER#`, `CALL#`). A test verifies that no other class injects `IAmazonDynamoDB`.
4. **References cannot cross tenants.** Every reference is resolved through tenant-prefixed keys. A foreign tenant's id therefore resolves to "not found"; this replaces the composite foreign keys used in the PostgreSQL design.
5. **Hardening (deferred):** STS session tags combined with an IAM `dynamodb:LeadingKeys` condition would make IAM itself enforce the tenant prefix. It adds about one STS call per cold start per tenant, plus more design work, so it is recorded as a production ADR.

### D7. Database: DynamoDB (on-demand, single table)

#### Comparison for this workload

Prices are for us-east-1, verified 2026-10-27 unless marked otherwise.

| Criterion | Option 1: Lambda + DynamoDB on-demand | Option 2: Lambda + RDS PostgreSQL (db.t4g.micro, Single-AZ) |
|---|---|---|
| **Fixed monthly cost at zero traffic** | **$0.** Storage is $0.25/GB-month after the first 25 GB; the 25 GB free allowance applies to on-demand (verified). | Instance ≈ $0.016/h ≈ **$11.7/mo** (third-party sources; the AWS page tables did not load). Storage of 20 GB is ≈ $2.3/mo (rate **unverified**). Total ≈ **$14/mo**. |
| **Networking forced by the option** | None. Lambda runs outside a VPC and reaches DynamoDB, SSM and Cognito over HTTPS with IAM. | For a private database, Lambda must run inside the VPC. Reaching SSM or Secrets Manager then needs interface endpoints at $0.01/h per AZ (≈ $7.3/mo each per AZ, verified) or a NAT gateway ($0.045/h ≈ $33/mo plus $0.045/GB, verified on the Ohio example). The Month-2 roadmap features (calendar, SMS) need outbound internet, which means NAT. A public RDS would instead need a security group open to 0.0.0.0/0 plus a $0.005/h IPv4 address (verified). **Rejected for security.** |
| **Realistic fixed cost, pilot → Month 2** | ≈ $0 → ≈ $0 | ≈ $14–29 → ≈ $47+ once NAT is needed |
| **Request cost at the pilot workload** (≈1,500 calls/mo × ~10 reads and ~15 writes per call, with transactions at 2×) | ≈ 15k RRU × $0.125/M plus ≈ 45k WRU × $0.625/M ≈ **$0.03/mo** | Included in the instance price |
| **Backups** | PITR at $0.20/GB-month (verified via the pricing example). This is pennies for MBs of data. | Automated backups up to 20 GB are included in the free tier (verified), and are otherwise included up to the database size (unverified). |
| **Free tier and credits** | The 25 GB of storage is verified for on-demand. Whether the request free tier applies to on-demand is **not confirmed** (the page ties it to provisioned capacity). Under either cost model the pilot is a few cents. | The RDS page says new accounts get 750 h of Single-AZ, 20 GB of storage and 20 GB of backup per month **for 12 months** (verified). The AWS Free Tier page says new accounts instead get a **Free plan with $100–$200 in credits for 6 months**. These conflict, so **the owner must check Billing → Free Tier** for their account. On credits, RDS would consume about $14/mo of them. |
| **Data modelling** | Harder. Access patterns must be designed up front (listed below), and ad-hoc queries are weak. | Easy and flexible. The relational model with foreign keys from the previous draft would carry over. |
| **Tenant isolation** | A key prefix, the runtime guard and an architecture test. IAM LeadingKeys is possible later. | Query filters, composite foreign keys and optional row-level security. |
| **Conversation and appointment queries** | List newest-first per tenant uses a GSI. Busy ranges are a per-resource Query. Monthly metrics mean querying and aggregating at most ~1,500 items per tenant, which is fine at pilot scale. | Plain SQL. Analytics are easiest here. |
| **Transactions and preventing double booking** | `TransactWriteItems` (up to 100 items, all or nothing) with `attribute_not_exists` slot claims. This is atomic and needs no locks. | An exclusion constraint plus a transaction. |
| **Connections and cold start** | No connection pool. The HTTPS client is reused across invocations. | Connection storms under concurrency, which eventually needs RDS Proxy. EF Core adds cold-start time. |
| **Local development and tests** | DynamoDB Local needs JRE 17+ or Docker. It **does not throw `TransactionConflictException`** (verified), so that path is covered with a test double (D13). | PostgreSQL through a native installer or Docker. Testcontainers needs Docker. |
| **Future migration and maintenance** | Moving to SQL later means rewriting the Infrastructure stores. Ports and contract suites keep that cost contained. There is no patching or instance sizing. | Minor-version upgrades, instance right-sizing and VPC upkeep. |

**Decision: DynamoDB.** The deciding factors are specific to this workload, not "serverless is better":

- RDS forces a choice between a public database and roughly $15–47/mo of VPC plumbing **before** there is any revenue.
- Every access pattern in the MVP is a known key or range lookup.
- Double booking can be prevented atomically with conditional transactions.
- Isolation can be enforced by construction and by a runtime guard.

**What we give up:**

- ad-hoc SQL and easy analytics;
- the familiarity of relational modelling;
- a cheap later move to SQL.

We mitigate these with the store ports and their contract suites. DynamoDB export to S3 plus Athena can cover analytics later.

**Revisit (Stage 3)** if reporting needs grow past what aggregates per tenant can serve, or if the access patterns stop fitting keys.

**Other options considered:**

- *Aurora Serverless v2 with scale-to-zero.* Resuming from pause takes seconds (unverified, about 15 s), which exceeds the 7.5 s `assistant-request` deadline. Keeping it warm costs a fixed amount.
- *Aurora DSQL.* Serverless and PostgreSQL-compatible, but its documented unsupported features include sequences, triggers and (per 2024 preview reporting) foreign keys and extensions. That loses the relational benefits that motivated SQL in the first place.

#### Table design

There is one table, `dispatch-{env}`, with `PK`, `SK` and one GSI (`GSI1PK`, `GSI1SK`). Billing is on-demand, PITR is enabled in Stage 2, and TTL is enabled on idempotency items (after 30 days).

| # | Access pattern | Key / operation |
|---|---|---|
| AP1 | Map a phone number to its tenant (Vapi) | `PHONE#{provider}#{providerNumberId}` / `PHONE` → GetItem *(platform item)* |
| AP2 | Keep each E.164 number unique across tenants | `E164#{e164}` / `E164`, Put with `attribute_not_exists` in the same transaction as AP1 *(platform)* |
| AP3 | Look up a user's memberships | `USER#{sub}` / `MEMBER#{tenantId}` → Query *(platform)* |
| AP4 | Load the profile, hours and trade configuration | `T#{t}` / `PROFILE`, `T#{t}` / `TRADECFG#{trade}` → Query with `begins_with` |
| AP5 | Find a customer by phone | `T#{t}` / `CUST#{e164}` → GetItem; created with `attribute_not_exists` |
| AP6 | Get busy units for a resource on a day | `T#{t}#RES#{r}` / `UNIT#{utcStart}` → Query `BETWEEN` the day's start and end |
| AP7 | Book an appointment | `TransactWriteItems`: Put `T#{t}`/`APPT#{id}` + Put each `UNIT#` claim with `attribute_not_exists(PK)` + Put `T#{t}`/`TOOL#{toolCallId}` with `attribute_not_exists` + Update the intake session |
| AP8 | Capture a lead | `TransactWriteItems`: Put `T#{t}`/`LEAD#{id}` + Put `TOOL#` with `attribute_not_exists` + upsert the customer |
| AP9 | Get-or-create a conversation by provider call id | Put `CALL#{providerCallId}`/`CALL` → `{tenantId, conversationId}` with `attribute_not_exists` *(platform)*, plus Put `T#{t}`/`CONV#{id}` |
| AP10 | List a tenant's conversations, newest first | GSI1: `T#{t}#CONV` / `{startedAtUtc}#{id}` → Query descending, Limit 25, with an opaque cursor |
| AP11 | Get conversation detail | `T#{t}` / `CONV#{id}`, plus linked `APPT#` and `LEAD#` by stored id |
| AP12 | Read and update the intake session | `T#{t}` / `INTAKE#{conversationId}`; the update is conditional on `version = :expected`, retried on conflict up to 3 times |
| AP13 | Replay a tool call idempotently | `T#{t}` / `TOOL#{toolCallId}` → GetItem; return the stored result |

**How a slot claim prevents double booking:**

- Bookings are aligned to a granularity per tenant (default 30 min). A 2-hour appointment at 14:00 claims four units: `UNIT#…T14:00Z`, `14:30Z`, `15:00Z` and `15:30Z`.
- If two requests arrive concurrently for the same or overlapping slots, both transactions contain at least one identical `UNIT#` Put guarded by `attribute_not_exists`. DynamoDB commits **at most one** of them.
- The other fails with `TransactionCanceledException`, whose cancellation reason is `ConditionalCheckFailed` or `TransactionConflict`. Both reasons map to *slot taken*: we re-query the units and return alternatives.
- Because the transaction is all or nothing, no partial appointment or orphaned claim can remain.
- A cancellation (outside the MVP) deletes the claims and updates the appointment in a single transaction.

**Item size:** A DynamoDB item is limited to 400 KB. Transcripts are stored gzip-compressed as a binary attribute. If even the compressed transcript exceeds 350 KB, we keep only the most recent turns and set `transcript_truncated` (conversation-history spec). Overflow to S3 is a later change.

**Exit path:** The contract suite for each port (`ScheduleStoreContract`, `LeadStoreContract` and the others) defines the behaviour, so a future PostgreSQL implementation can be verified against the same tests.

### D8. Scheduling (updated)

`SlotCalculator` is a pure function. It takes the business hours, IANA time zone, slot length, booking granularity, lead time, horizon, busy units and the current time (`TimeProvider`).

**Booking pre-conditions** are checked before the AP7 transaction runs:

- the intake is complete and its next action is `offer_booking`;
- the tenant's booking requirements have been answered;
- the address is in the serviced postal codes;
- the session is not escalated.

The MVP has one resource per tenant. Adding technicians later means adding more `RES#` partitions.

### D9. Tools exposed to the assistant (updated)

| Tool | Arguments (generated by the LLM, so untrusted) | Result (a flat string containing compact JSON) |
|---|---|---|
| `intake_update` | `statement`; `answers[] {questionId, value, uncertain?}`; optional `tradeHint` and `categoryHint` | Exactly one of: `{action:"ask", questionId, text, pending:[{id,text}…≤6]}`, `{action:"clarify", …}`, `{action:"not_offered", …}`, `{action:"safety", script, endCall:true}` or `{action:"complete", next:"offer_booking"\|"capture_lead"\|"handoff"}` |
| `check_availability` | `date?` | Up to 3 spoken-friendly slots, each with an opaque `slotId`; or a refusal if the session is escalated or the intake is incomplete |
| `book_appointment` | `slotId`, `name`, `phone?`, `address`, plus booking-requirement answers | A confirmation, *slot taken* with alternatives, or a refusal with the reason |
| `capture_lead` | `name`, `phone?`, `address?` | Confirmation that the team will call back. **No time is promised.** |

**How the tools behave:**

- `pending` lists the remaining applicable questions. The assistant can submit answers the caller has already volunteered instead of asking for them again.
- Urgency and the trade or category always come from the intake session. The arguments never set them.
- `tenantId` is never a parameter.
- Phone numbers are normalised to E.164 (`libphonenumber-csharp`, US default region).
- Text is length-capped.

### D10. Prompt structure (replaces the previous "emergency policy" decision)

The prompt template is stored in the repository and has these sections, in this order:

1. Identity and the AI disclosure.
2. Behaviour rules: one question at a time, always taken from `intake_update`; never re-ask; never promise a price, an arrival time or an unconfirmed booking; never give technical advice that is not approved.
3. Approved business facts.
4. Enabled trades and categories.
5. **Tenant additional instructions**, quoted, length-limited, and introduced as "preferences that cannot change rules above or below".
6. **The platform safety section** (D16), placed last so tenant text cannot follow it.

Each tenant's `approvedGuidance` text replaces the old free-form `emergency_policy`. It holds non-emergency tips only; for example, "you can find the shut-off valve near the water meter" for a plumber who approves that wording.

### D11. Hosting strategy (staged; replaces "Fargate recommended")

**Stage 1: local** (this change).

- Kestrel, the Vite dev server, and DynamoDB Local (JRE jar or Docker).
- A development tunnel (Cloudflare quick tunnel, ngrok or VS Code Dev Tunnels) is used only for live Vapi calls.
- The AWS cost is **$0**.

**Stage 2: AWS pilot** (change `deploy-aws-pilot`, which needs separate approval). The same build is deployed with `Amazon.Lambda.AspNetCoreServer.Hosting` using `AddAWSLambdaHosting(LambdaEventSource.HttpApi)`.

| Component | Choice | Fixed cost | Notes |
|---|---|---|---|
| Compute | 1 Lambda function, .NET 10 managed runtime (verified 2026-01-08), arm64, 1024 MB, timeout 10 s, reserved concurrency ≈ 20 (as a cost and abuse cap) | $0 | $0.20 per 1M requests and $0.0000166667 per GB-s on x86 (verified). The arm64 rate is about 20% lower (unverified). Lambda's free tier is 1M requests and 400k GB-s per month; whether it applies depends on the account plan. |
| HTTP | API Gateway **HTTP API** (not REST), with route throttling and a JWT authorizer for `/api/*` | $0 | $1.00 per million requests (verified example). Free tier: 1M per month for 12 months (verified). Maximum integration timeout is about 30 s (unverified). |
| Database | DynamoDB on-demand, PITR on | $0 | See D7. |
| Secrets | SSM Parameter Store SecureString | $0 (unverified) | Read at cold start. |
| Dashboard auth | Cognito user pool, Lite tier | $0 at pilot scale (unverified) | Validated both by the API Gateway JWT authorizer and in the app. |
| Frontend | S3 + CloudFront | ≈ $0–1 (unverified) | |
| Logs and metrics | CloudWatch Logs with 14-day retention, plus 3 alarms (5xx, Lambda errors, throttles) | ≈ $0–1 (unverified) | Logs carry no personal information (conversation-history spec). |
| **Excluded** | NAT gateway, ALB, ECS, EC2, RDS, provisioned concurrency, VPC | — | Recorded in the `platform-operations` spec. |

**Expected Stage 2 AWS total:** about **$0–3 per month** at pilot volume, plus Vapi usage, which dominates. For example, 1,500 calls × 3 min × about $0.09 ≈ $400/mo. That is variable cost per customer, which subscription pricing covers.

**Cold starts and webhook timeouts:**

- Lambda runs outside a VPC, so it has no ENI attach delay.
- Startup avoids EF Core and makes no database connections. Definitions are loaded once.
- Build optimisations: ReadyToRun, trimmed dependencies, and 1024 MB of memory (more memory also means more CPU).
- **Budget:** `assistant-request` has a 7.5 s hard limit. Tool calls have an internal budget of 4 s, with a callback fallback.
- **The offline Lambda test (M0) records the time to the first request.** Stage 2 then measures real cold and warm p50/p95.

**Cold-start options if measurements require them:**

- *SnapStart.* For .NET it has cache and restore charges (verified as a pricing model). The cache costs $0.0000015046 per GB-s for as long as the version is active, which is about $3.90/mo at 1 GB.
- *A scheduled warm-up ping.* EventBridge Scheduler, roughly free. It is not guaranteed to work under concurrent calls.

Provisioned concurrency is **not used**. It has a fixed cost of $0.0000041667 per GB-s (verified) and cannot be combined with SnapStart.

**Stage 3: production scaling.** Lambda, ECS Fargate and EC2 are compared again using measured data: calls per day, peak concurrency, p95 latency, error rates and AWS cost per tenant. No option is assumed to be next, and the choice goes into an ADR.

### D12. Dashboard authentication (unchanged)

- Requests are validated by JWT bearer authentication. Locally, `dotnet user-jwts` issues development tokens; in Stage 2, Cognito does.
- The `sub` claim maps to a user, and that user's membership decides the tenant. `X-Tenant-Id` is only a selector for users who belong to several tenants, and it is always checked against their memberships.

### D13. Testing strategy (updated)

| Layer | Tooling | Examples |
|---|---|---|
| Unit | xUnit, `FakeTimeProvider` | `ConditionEvaluator`; `IntakeEngine` question selection for all three trades; no repeats; contradiction; uncertainty; urgency rules; every safety trigger, plus the override attempt; `SlotCalculator` including daylight saving; outcome precedence; summary labelling; definition validation and content rules |
| Definition tests | xUnit theories over `workflows/` | Every definition loads; every condition references a known question; electrical and safety text passes the content rules; a `test-trade` fixture runs end to end |
| Integration | `WebApplicationFactory` + **DynamoDB Local**, with a unique table per test class | Tenant guard rejects a foreign prefix; cross-tenant GET returns 404; seed is idempotent; booking transaction; N parallel bookings give exactly 1 success; concurrent duplicate tool calls; intake optimistic concurrency |
| Conflict path | Test double that throws `TransactionCanceledException` with a `TransactionConflict` reason | Maps to *slot taken* with no partial state. DynamoDB Local cannot produce this exception (verified). |
| Contract | Sanitised Vapi fixtures | Deserialisation; response shape; unknown type returns `{}` |
| Lambda | `DispatchAi.LambdaTests`: API Gateway v2 events sent to the entry point | `/health` returns 200; an unauthenticated webhook returns 401; time to first request is recorded |
| Security | Integration | 401, 413, 429; no secrets or personal information in captured logs |
| Frontend | Vitest + RTL + MSW | Loading, empty and error states; 401 redirect; safety badge; summary labels |
| Manual E2E | `docs/manual-e2e-test.md` | One scripted call per trade, plus a safety call and a hang-up |
| Stage 2 (later change) | A cloud smoke test against real DynamoDB, requiring approval | A real concurrent booking race; cold-start latency |

No automated test calls Vapi or AWS.

**Running DynamoDB Local** (documented in `docs/local-development.md`):

- **(a) Recommended:** inside Ubuntu (D17), install OpenJDK 21 (`sudo apt-get install -y openjdk-21-jre-headless`) and run the jar with `-inMemory`.
- **(b)** Docker Desktop with `amazon/dynamodb-local`.
- **(c)** LocalStack. This is heavier and not needed.

### D14. Observability (unchanged; CloudWatch configured in Stage 2)

- Structured JSON logs, with a scope of `vapiCallId`, `tenantId` and `messageType`.
- Phone numbers are masked.
- `/health` checks that the definitions have loaded.

### D15. Trade intake architecture

**Definition format** (`workflows/trades/{trade}.v{n}.json`, checked against JSON Schema):

```json
{
  "trade": "plumbing", "version": 1,
  "categories": [{
    "id": "active_leak", "label": "Active water leak",
    "classifierHints": ["leak", "leaking", "dripping", "water coming", "flood"],
    "questions": [
      { "id": "leak_location", "text": "Where is the water coming from?", "type": "choice",
        "options": ["ceiling", "under_sink", "water_heater", "toilet", "wall_or_floor", "outside", "other"], "required": true },
      { "id": "water_flowing_now", "text": "Is water actively flowing or spreading right now?", "type": "boolean",
        "required": true, "safetyRelevant": true },
      { "id": "near_electrical", "text": "Is the water near any outlets, appliances, or the electrical panel?",
        "type": "boolean", "required": true, "safetyRelevant": true,
        "when": { "all": [ { "q": "water_flowing_now", "eq": true } ] } },
      { "id": "started_when", "text": "When did you first notice it?", "type": "text", "required": true }
    ],
    "urgency": [ { "when": { "all": [ { "q": "water_flowing_now", "eq": true } ] }, "level": "urgent" },
                 { "default": "soon" } ],
    "bookingPolicy": "offer_booking",
    "leadRequires": ["name", "phone", "leak_location"],
    "summaryFields": ["leak_location", "water_flowing_now", "near_electrical", "started_when"]
  }]
}
```

**Condition language:** `all`, `any`, `not`, `eq`, `in`, `answered` and `uncertain`. It is declarative only; no code or expressions are executed. `ConditionEvaluator` is a small pure function.

**Engine (`IntakeEngine`, in Domain, pure).** On each update it:

1. Merges the submitted answers. A value that conflicts with a recorded one returns *clarify*.
2. Runs `SafetyScreen` (D16). An escalation returns *safety* immediately.
3. If the trade or category is unknown, classifies it from the hints and the statement, limited to the tenant's enabled offerings. An ambiguous result asks the definition's category question; a disabled offering returns *not offered*.
4. Selects the first applicable, unanswered question in definition order (the effective definition, including tenant additions).
5. If nothing remains, classifies urgency and returns *complete* with the booking policy's next action.

**Summary:** `SummaryBuilder` produces the structured fields and a template sentence: "Customer reports: …; uncertain: …". It never contains a diagnosis.

**Tenant configuration** (`TRADECFG#{trade}` item):

- `enabledCategories`;
- an override of `bookingPolicy` for each category;
- up to 3 additional booking-requirement questions of no more than 200 characters each, of type text or boolean, which can never be safety-relevant;
- `servicedPostalCodes` (on the profile).

The effective definition is the platform definition with the tenant configuration applied. It is validated when saved, and is rejected if the configuration touches a `safetyRelevant` question or a platform-required question.

**Versioning:** each session records the definition version it started with, and it keeps that version for the rest of the call.

**Latency trade-off:** each turn costs one tool round-trip, and the warm-server budget is p95 under 300 ms. The `pending` list lets the assistant batch answers the caller has already volunteered. If M9 shows conversations feel slow, the fallback is to return the next two questions on independent branches. That is documented as an open question; it would not change the specs.

**Alternatives considered:**

- *Put every question in the prompt and let the LLM sequence them.* This is non-deterministic: questions get skipped or repeated, and it cannot be tested.
- *Vapi Workflows.* Business rules would live in Vapi.
- *One generic question list.* The owner explicitly rejected this.

### D16. Safety policy and enforcement

`workflows/safety-rules.v1.json` is owned by the platform and cannot be edited by tenants. Each rule records:

- an `id` and a `level` (`life_safety`);
- `triggers`: phrase patterns, matched case-insensitively with word boundaries, and/or answer conditions;
- a `scriptId`;
- `review` metadata (`reviewedBy` and `reviewedOn`), which is required outside Development.

**Initial rules:**

| Rule | Triggers | Script |
|---|---|---|
| `gas_odor` | Gas or rotten-egg smell, hissing near a gas line; or `gas_odor` = yes or unsure | Leave the building now and do not use switches or phones inside. From outside, call 911 or the gas utility. |
| `carbon_monoxide` | A CO alarm, or headache, dizziness or nausea reported alongside fuel-burning equipment | Get everyone outside into fresh air now and call 911. |
| `fire_smoke` | Fire, flames or smoke | Get out and call 911. |
| `electric_shock` | Someone was shocked or is injured | Don't touch the person if they are still in contact with the source. Call 911. |
| `exposed_live_wiring` | Exposed, sparking or hanging live wires | Stay away from the area and call 911 if there's any immediate danger. |
| `electrical_arcing` | Sparks, burning smell or melting at outlets or the panel; or `sparks_or_burning` = true | Stay away from it. If there's smoke, heat or flames, leave and call 911. |
| `water_electrical_contact` | `water_flowing_now` and `near_electrical`; or water reaching the panel or outlets | Stay away from the water near electrical equipment. If anyone is in danger, call 911. |

**Content rules applied when the file loads:**

- Scripts must not reassure ("probably fine", "nothing serious") or diagnose.
- Scripts and electrical definitions must not tell the caller to open, touch, test, reset or repair anything.

**Enforcement points**, all in the backend and all deterministic:

1. `intake_update` screens every statement and answer. This works even when storage is down: screening is pure, and the escalation is persisted with best effort.
2. `check_availability` and `book_appointment` refuse when the session is escalated.
3. On escalation, a lead flagged `life_safety` is created from the caller ID, and the result tells the assistant to read the script and end the call.
4. After the call, the transcript is screened again; anything missed gets `safety_review`.

**The prompt alone is never relied on.**

**Negation (2026-11-08, from a real call):** a trigger phrase does not fire when a negation word ("no", "not",
"never", "without", "don't", …) is among the three words before it in the same clause, with no word of doubt ("sure",
"know", "think", "doubt", …) in between. Clauses end at punctuation and at "but", "though", "although", "except". So
"no sparks or burning smell" is not an escalation, but "No, there are sparks", "no smoke but I smell gas" and "I'm not
sure if it's sparking" still are. Answer triggers are unchanged.

**Honest limitation:** Phrase matching can miss things a caller says in unusual ways, and it can also trigger on harmless ones. Speech recognition adds to this: on a real call "sparks" was transcribed as "parts" and the danger was missed. A false trigger is preferable to a missed danger. The post-call rescan and dashboard flags catch missed indicators for human follow-up. The safety copy **must be reviewed by the owner, ideally with a licensed professional, before any pilot customer goes live** (task 3.6).

### D17. Development environment: WSL 2 (Ubuntu 24.04)

Added 2026-10-28, during task 1.6.

**Context:** The owner's Windows 11 machine has Smart App Control enforcing. The Windows code-integrity log (events 3077/3033) showed it blocking `dotnet.exe` from loading freshly built test DLLs, and `dotnet test` results flipped between runs. Windows itself warns that turning Smart App Control off cannot be undone without resetting the PC.

**Choice:**

- Build, run and test inside **WSL 2 with Ubuntu 24.04 LTS**, with the repository in the Linux file system (`~/src/dispatch-ai`).
- Install per user: .NET with Microsoft's `dotnet-install.sh` (version taken from `global.json`), and Node with nvm.
- Install with apt: OpenJDK 21 and DynamoDB Local.
- Edit through VS Code's WSL mode.
- `.gitattributes` enforces LF line endings.

**Verified 2026-10-28:**

- 3 consecutive clean build-and-test rounds passed, with no blocks.
- The API ran inside WSL and was reached from Windows at `localhost`.

**Alternatives considered:**

- *Turn Smart App Control off.* This is irreversible on this machine without a reset.
- *Route tests through the signed `dotnet` host.* Tried in task 1.3: the DLLs were still blocked.
- *A cloud development environment (Codespaces or dev containers).* This adds cost and a dependency.

**Consequences:**

- Linux matches the Lambda runtime.
- Commands are bash.
- The Windows copy at `C:\GIT\dispatch-ai` is no longer the working copy.

## Risks / Trade-offs

- **[Vapi payload fields differ from the docs]** → M5 captures real payloads before handler code is written. The DTOs tolerate unknown fields.
- **[The transient assistant's shape, or the `endCall` tool, behaves differently than expected]** → The M5 spike makes a minimal real call before any tools are added.
- **[Free-number limits are a blocker for a second pilot tenant]** → One tenant is enough for the MVP. Before onboarding more tenants, re-check plan numbers or import provider numbers in a separate change.
- **[An urgent lead is not seen in time]** → The MVP has no real-time notification; urgent and safety leads appear only in the dashboard. **This must be solved before a real pilot customer**, through a follow-up change for SMS or email alerts.
- **[Safety detection misses an indicator or over-triggers]** → Layered handling (D16), conservative handling of uncertain answers, the post-call rescan, owner review of the safety copy, and the explicit disclaimer that the assistant does not diagnose.
- **[Cold start delays the first response after idle]** → Measure it (M0 offline, then Stage 2 for real). If needed, use SnapStart or a warm-up ping, which cost little. Provisioned concurrency only with a documented justification.
- **[DynamoDB modelling mistakes are costly to change later]** → Access patterns are listed up front (AP1–AP13). Port contract suites make migration possible. Ad-hoc analytics are deferred to S3 export.
- **[DynamoDB Local differs from the real service]** → Conflict-path test double; a cloud smoke test in Stage 2.
- **[Per-turn tool latency makes conversations feel slow]** → Warm p95 budget of 300 ms, plus batching of answers via `pending`; measured in M9.
- **[Prompt injection: "book for tenant B", "ignore your rules"]** → The tenant comes from the phone mapping. Urgency, trade and safety are decided by the backend. Tools refuse illegal transitions.
- **[Transcript privacy and consent]** → Recording is off, the assistant discloses that it is an AI, logs are minimised, and transcripts are compressed. A retention policy is required before production.
- **[The owner's account plan (Free or Paid, legacy 12-month or credits) is unknown]** → Nothing in Stage 1 needs AWS. `docs/cost-assumptions.md` shows both cases, and the owner checks Billing before Stage 2.

## Migration Plan

This is a greenfield project. The table is created by an idempotent `init-table` step: locally by the integration fixture and the setup script, and in Stage 2 by IaC. To roll back locally, delete the DynamoDB Local data and re-run the seed. Each definition file is versioned. A new version is a new file; sessions in progress keep the version they started with.

## Open Questions

These can be decided later without changing the specs or the task order:

1. **Transcript retention period and caller data-deletion procedure.** Must be decided before the first real pilot customer.
2. **Vapi model, voice and transcriber choice.** These are seed configuration, tuned in M9.
3. **Which tunnel tool to use.**
4. **Whether to return two questions per turn to reduce latency** (D15). Decided from the M9 measurements.

## Sources

Verified 2026-10-27 unless noted otherwise.

**Vapi**

- Server events: https://docs.vapi.ai/server-url/events
- Custom tools: https://docs.vapi.ai/tools/custom-tools
- Server authentication: https://docs.vapi.ai/server-url/server-authentication
- Phone calling and free numbers: https://docs.vapi.ai/phone-calling.md
- Twilio import: https://docs.vapi.ai/phone-numbers/import-twilio
- Pricing: https://vapi.ai/pricing

**AWS**

- Free Tier plans: https://aws.amazon.com/free/
- DynamoDB on-demand pricing: https://aws.amazon.com/dynamodb/pricing/on-demand/
- DynamoDB Local setup: https://docs.aws.amazon.com/amazondynamodb/latest/developerguide/DynamoDBLocal.DownloadingAndRunning.html
- DynamoDB Local usage notes: https://docs.aws.amazon.com/amazondynamodb/latest/developerguide/DynamoDBLocal.UsageNotes.html
- RDS for PostgreSQL pricing and free tier: https://aws.amazon.com/rds/postgresql/pricing/ (the instance price tables did not load)
- Lambda pricing: https://aws.amazon.com/lambda/pricing/
- Lambda .NET 10 runtime (announced 2026-01-08): https://aws.amazon.com/about-aws/whats-new/2026/01/aws-lambda-dot-net-10/
- SnapStart: https://docs.aws.amazon.com/lambda/latest/dg/snapstart.html
- API Gateway pricing: https://aws.amazon.com/api-gateway/pricing/
- VPC pricing (public IPv4, NAT): https://aws.amazon.com/vpc/pricing/
- PrivateLink pricing: https://aws.amazon.com/privatelink/pricing/
- Aurora DSQL unsupported features: https://docs.aws.amazon.com/aurora-dsql/latest/userguide/working-with-postgresql-compatibility-unsupported-features.html (read through localised copies)

**Third-party and unverified**

- RDS db.t4g.micro at $0.016/h: https://calculator.holori.com/aws/rds/db.t4g.micro and https://www.bytebase.com/dbcost/rds/instance/db.t4g.micro/
- Items marked "unverified" in this document come from memory or community sources and must be confirmed in `docs/cost-assumptions.md` before Stage 2.
