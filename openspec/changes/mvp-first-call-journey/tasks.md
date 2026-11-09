# Tasks

> Each group is one milestone (M0–M9). Every milestone must leave `dotnet build` and `dotnet test` green.
> The trade workflow data model (M2) and the pure intake and safety engines (M3) are built **before** any Vapi orchestration (M5–M6).
> **Prerequisite (owner approval):** install a JRE 17+ for DynamoDB Local before M1. Docker Desktop is the optional alternative (design D13).

## 1. M0: Repository foundation and Lambda compatibility

- [x] 1.1 Extend `.gitignore` for Node/Vite, `.env.*` (keep `.env.example`), `captures/` and DynamoDB Local data. Verify with `git check-ignore web/node_modules .env.local captures/x.json`.
- [x] 1.2 Create `DispatchAi.slnx` containing:
  - `src/DispatchAi.{Api,Application,Domain,Infrastructure}`
  - `tests/DispatchAi.{UnitTests,IntegrationTests,LambdaTests}`

  All projects target `net10.0` and follow the dependency rule in design.md. Verify that `dotnet build` succeeds.
- [x] 1.3 Add the following, then verify that `dotnet build` reports zero warnings:
  - `Directory.Build.props`: nullable enabled, warnings as errors;
  - `Directory.Packages.props`;
  - `.editorconfig`.
- [x] 1.4 Add a `/health` endpoint and a `WebApplicationFactory` smoke test. Verify with `dotnet test`.
- [x] 1.5 Add `Amazon.Lambda.AspNetCoreServer.Hosting` with `AddAWSLambdaHosting(LambdaEventSource.HttpApi)`. Add LambdaTests that send API Gateway v2 events to the entry point. Verify:
  - `/health` returns 200;
  - the time to the first request is printed in the test output (platform-operations spec).
- [x] 1.6 Write `docs/local-development.md`. It must cover:
  - DynamoDB Local via a JRE (recommended), via Docker, and via LocalStack;
  - User Secrets;
  - running the tests with no AWS credentials.

  Verify by running the documented commands on this machine.
- [x] 1.7 Write `docs/architecture.md`, ADRs `docs/adr/0001`–`0017` (one per design decision, D1–D17) and `docs/telephony.md` (the D3 feature matrix). Update `README.md` with links to them. Verify that every ADR names the alternatives considered.
- [x] 1.8 Write `docs/cost-assumptions.md`. For each line item it must give: the ongoing price, the free tier or credits (stated separately), the source, the date verified, and whether the cost is fixed. Mark unverified items. Verify against the scenarios in the platform-operations spec.

## 2. M1: Persistence and tenancy (DynamoDB)

- [x] 2.1 Add `AWSSDK.DynamoDBv2` and an idempotent `init-table` step that creates the table, GSI1 and TTL. Add an integration fixture that creates a uniquely named table per test class on DynamoDB Local. If the emulator is not running, the fixture must fail fast with setup instructions. Verify both a passing run and the missing-emulator message.
- [x] 2.2 Implement `ITenantContext` (set once), the `TenantKeys` builder, `TenantScopedTable` (with the prefix guard) and `PlatformTable`. Verify with unit and integration tests:
  - a foreign prefix is rejected before any request is sent;
  - access with no context is rejected;
  - setting the context twice throws.
- [x] 2.3 Add architecture tests. They must fail on a deliberate violation and pass on the clean code:
  - no store method has a tenant id parameter;
  - only `TenantScopedTable` and `PlatformTable` may inject `IAmazonDynamoDB`.
- [x] 2.4 Implement the profile and phone-mapping stores (AP1, AP2, AP4), including validation and transactional E.164 uniqueness. Verify integration tests for every business-profile spec scenario.
- [x] 2.5 Implement the membership store (AP3). Add a cross-tenant reference test: a tenant B customer id used under tenant A resolves as not found. Verify against the tenancy spec scenarios.
- [x] 2.6 Implement the `seed` command and `seed/demo-tenant.json` (no secrets; plumbing, HVAC and electrical enabled). Verify that running the seed twice leaves one tenant, one profile and one phone mapping.

## 3. M2: Trade workflow and safety definition model (before orchestration)

- [x] 3.1 Define the domain model for workflow definitions and the declarative condition language (`all`, `any`, `not`, `eq`, `in`, `answered`, `uncertain`), plus `ConditionEvaluator`. Verify with unit tests for each operator and for nested conditions.
- [x] 3.2 Add the definition loader and validator: JSON Schema, plus checks for unknown question references, duplicate ids, unreachable required questions, and the content rules. Verify with unit tests for each rejection, including the "dangling condition" and "unsafe instruction" scenarios in the trade-intake spec.
- [x] 3.3 Write `workflows/trades/plumbing.v1.json`, `hvac.v1.json` and `electrical.v1.json`, covering every category listed in the trade-intake spec. Verify with definition tests: they load, contain the required categories, and pass the content rules.
- [x] 3.4 Write `workflows/safety-rules.v1.json` with the D16 rules and scripts, and add the review-metadata check that runs at startup outside Development. Verify with unit tests for the "unreviewed rules" and "reassuring script" scenarios.
- [x] 3.5 Implement the tenant trade configuration (`TRADECFG#`): enabled categories, booking-policy overrides, extra booking questions and serviced postal codes. Add the effective-definition merge, which rejects any change to safety-relevant or platform-required questions. Verify with unit and integration tests for the tenant-customisation scenarios in the trade-intake spec, including that tenant A's configuration does not apply to tenant B.
- [ ] 3.6 **Owner review:** the owner (ideally together with a licensed professional) reviews `docs/safety-policy.md` and the safety scripts, then records the review metadata. Verify that the review fields are filled in and that the app starts with `ASPNETCORE_ENVIRONMENT=Staging`.

## 4. M3: Intake engine and safety screening (pure domain)

- [x] 4.1 Implement `IntakeEngine`: merging answers, contradiction detection (returns *clarify*), uncertain answers, exactly one next question, and the `pending` list. Verify with unit tests for the trade-intake scenarios "single question", "volunteered answer skips", "contradiction" and "unsure answer accepted once".
- [x] 4.2 Implement category classification limited to the tenant's enabled offerings, returning *not offered* otherwise. Verify with unit tests for the "electrical request to plumbing-only business" and "multi-trade business asks which trade" scenarios.
- [x] 4.3 Add trade-specific flow tests:
  - plumbing: an active flow triggers `near_electrical`; a drip skips it;
  - HVAC: the cooling branch, and the heating-with-gas branch screening first;
  - electrical: the flicker scope question first, and the breaker question only when relevant.

  Verify that all of them pass.
- [x] 4.4 Implement `UrgencyClassifier` and the completion step (next action from the effective booking policy). Verify with unit tests for the urgency and "lead-only category" scenarios.
- [x] 4.5 Implement `SafetyScreen` (phrase and answer triggers; an uncertain answer to a safety question escalates) and integrate it into the engine before question selection. Verify with unit tests for every call-safety detection scenario, plus the "tenant instructions attempt an override" scenario.
- [x] 4.6 Implement `SummaryBuilder` (structured fields plus a "Customer reports…" sentence, with no diagnosis field). Verify with the unit test for the summary-labelling scenario.
- [x] 4.7 Add a `test-trade` fixture definition. Verify that the engine runs it with no code changes (trade-intake spec, "new trade added" scenario).

## 5. M4: Scheduling and lead capture

- [x] 5.1 Implement `SlotCalculator` (granularity, hours, time zone, lead time, horizon, busy units, maximum of 3 results). Verify with unit tests for the scheduling availability scenarios, including daylight saving.
- [x] 5.2 Implement the `IScheduleStore` busy-units query (AP6) and the booking transaction (AP7) with slot claims. Verify with integration tests:
  - a successful booking;
  - overlapping lengths are rejected;
  - N parallel bookings for the same slot produce exactly one success;
  - another tenant's appointment does not block.
- [x] 5.3 Map `TransactionCanceledException` to *slot taken* with alternatives, whether the reason is `ConditionalCheckFailed` or `TransactionConflict`. Verify with a test double that throws a `TransactionConflict` and confirms no partial state is left.
- [x] 5.4 Implement the booking pre-conditions (intake complete with `offer_booking`, requirements answered, postal code serviced, not escalated). Verify with tests for the scheduling scenarios "booking before intake complete" and "address outside service area", and the call-safety scenario "booking attempt after escalation".
- [x] 5.5 Implement phone normalisation, text truncation, and `CaptureLead` (AP8). Urgency comes from the engine, and caller ID is used when no phone is given. Verify with tests for every lead-capture scenario.
- [x] 5.6 Implement the intake-session store (AP12) with a version-conditional update and retry. Verify the trade-intake "concurrent updates" scenario with an integration test.
- [x] 5.7 Write `ScheduleStoreContract`, `LeadStoreContract` and `IntakeSessionStoreContract` as reusable test suites run against the DynamoDB implementations. Verify that they pass.

## 6. M5: Vapi boundary and payload capture

- [x] 6.1 **Owner action:** create the Vapi account, claim the free number, install a tunnel tool, and put the secret in User Secrets. Document the steps in `docs/local-development.md`. Verify that the tunnel reaches `/health`.
- [x] 6.2 Add `POST /webhooks/vapi` with:
  - authentication against the current and previous secrets, compared in constant time;
  - a 1 MB body limit;
  - rate limiting;
  - header redaction in logs.

  Verify with tests for 401 (missing), 401 (wrong), acceptance of the previous secret, 413, 400 and 429, plus a log-capture test for the secret.
- [x] 6.3 Add a capture mode for Development only (writing to `captures/`) and a minimal hard-coded assistant. **Owner places a real call.** Verify that the greeting is spoken and that the payloads are captured.
- [x] 6.4 Sanitise the captured payloads into `tests/.../Fixtures/vapi/`. Record the confirmed field paths, argument encoding, tool timeout, and the behaviour of `endCall` and `serverMessages` in design.md D2. Verify with a grep script that the fixtures contain no real personal information.
- [x] 6.5 Add typed DTOs and a router keyed on message type, where an unknown type returns `{}`. Verify with contract tests over every fixture.
- [x] 6.6 Add tenant resolution from the phone-number id (AP1), conversation get-or-create (AP9), and removal of the capture mode. Verify with tests for the "unknown number" scenarios (assistant request and tool call) and "tenant id in tool arguments is ignored".

## 7. M6: Assistant construction and tools

- [x] 7.1 Implement the prompt template and `AssistantBuilder` with the section order from D10, tools carrying `server.headers`, a limited `serverMessages` list and recording turned off. Verify with:
  - unit tests for the scenarios "assistant reflects tenant configuration" and "behaviour rules present", and that the safety section comes last;
  - an integration test that the response arrives in under 1 s while warm.
- [x] 7.2 Implement the tool dispatcher: one result per `toolCallId`, `result` XOR `error`, HTTP 200 always, a 4 s budget per tool, and a callback fallback. Verify with contract tests for the voice-agent-integration tool scenarios.
- [x] 7.3 Wire `intake_update` to the engine and session store. Escalation must not depend on storage. Verify with:
  - integration tests for "intake update returns next question" and "returns safety escalation";
  - a test for "storage unavailable during a safety trigger".
- [x] 7.4 Wire `check_availability`, `book_appointment` and `capture_lead` to the M4 use cases, and create the flagged lead from caller ID on escalation. Verify with integration tests for "booking attempt after escalation", "lead from caller ID" and "no further questions after escalation".
- [x] 7.5 Add tool idempotency (AP13), with a stored result and `attribute_not_exists`. Verify with tests for "duplicate booking delivery" and "concurrent duplicate deliveries".
- [x] 7.6 Add a failure test: with the emulator stopped, `check_availability` returns HTTP 200 and an error that suggests a callback.

## 8. M7: Call ingestion and dashboard API

- [x] 8.1 Implement `end-of-call-report` ingestion:
  - upsert by call id;
  - store the transcript gzip-compressed, truncating the oldest turns if it is over the limit;
  - derive the outcome using the precedence rules;
  - re-screen the transcript for safety issues.

  Verify with tests for "report stored", "duplicate report", "escalation takes precedence", "very long call" and "missed indicator flagged after the call".
- [x] 8.2 Add log masking. Verify the "logging a stored call" scenario with a log-capture test.
- [x] 8.3 Add JWT bearer authentication (`user-jwts` locally) and membership middleware. Verify with tests for 401, 403 and "query-string tenant ignored".
- [x] 8.4 Add `GET /api/conversations` (via the GSI1 cursor) and `GET /api/conversations/{id}`. The responses include the intake summary, safety flags and linked records. Verify with tests for "paged list", "detail with booking" and "another tenant's id returns 404".
- [x] 8.5 Enable OpenAPI in Development and write `docs/api.md`. Verify that `/openapi/v1.json` lists both endpoints.

## 9. M8: Dashboard web

- [x] 9.1 Scaffold `web/` with Vite, React, TypeScript, Tailwind, ESLint and Vitest. Verify that `npm run build`, `npm run lint` and `npm test` all pass.
- [x] 9.2 Add a typed API client and a sign-in page that works in development only and accepts a `user-jwts` token. Verify the redirect on 401 with an MSW test.
- [x] 9.3 Build the conversation list. It shows trade, urgency and outcome, and a safety indicator with a text label. It has loading, empty and error-with-retry states. Verify with component tests for each scenario.
- [x] 9.4 Build the conversation detail view. It shows the intake summary labelled "customer-reported", the transcript, the outcome and flags, linked records, and a not-found state. Verify with component tests.
- [x] 9.5 Add a secret scan of the built bundle. Verify that it passes on a clean build and fails when a test secret is planted.

## 10. M9: End-to-end verification (local, Stage 1)

- [x] 10.1 Write `docs/manual-e2e-test.md` with scripted calls:
  - a plumbing active leak, booked;
  - an HVAC no-heat call, captured as a lead;
  - an electrical flickering-lights call, booked;
  - an electrical sparking outlet, which must escalate for safety;
  - a hang-up.

  Verify that every step runs as written.
- [ ] 10.2 **Owner and Claude:** run the five calls. Verify that each one shows the expected outcome, summary and flags in the dashboard. Record the per-turn latency, any prompt tuning, and the Vapi cost per minute as billed.
- [x] 10.3 Run the full quality gate: `dotnet build`, `dotnet test` (with DynamoDB Local), `npm run lint`, `npm test` and `npm run build`. Record the commands and their results in the change summary, and update `docs/cost-assumptions.md` with the measured Vapi cost.

## Workflow follow-up

- After the owner approves the M9 results, sync the specs and archive this change.
- Propose `deploy-aws-pilot` (Stage 2): Lambda + API Gateway HTTP API + DynamoDB + Cognito + Parameter Store + CloudWatch, deployed with IaC. Include a CDK synth assertion that rules out NAT gateways, load balancers, EC2/ECS, RDS and provisioned concurrency; a cloud smoke test (a real concurrent booking race and cold-start p95); and a teardown procedure.
- Propose `urgent-lead-notifications` before any real pilot customer goes live (see the design risk about urgent leads not being seen in time).
- Later, as separate changes: an SMS and telephony provider comparison, a calendar integration, Stripe billing, and the Stage 3 hosting re-evaluation using measured data.

## Verification record (task 10.3, 2026-11-06)

Run in WSL from `~/src/dispatch-ai` at commit `e9482ab` plus the 10.3 documentation changes, with DynamoDB Local on
port 8000:

| Command | Result |
|---|---|
| `dotnet build DispatchAi.slnx --no-incremental` | 0 warnings, 0 errors |
| `dotnet test --solution DispatchAi.slnx` | 809 passed, 0 failed, 0 skipped (7.9 s) |
| `npm run lint` (in `web/`) | `eslint . --max-warnings 0`: no problems |
| `npm test` (in `web/`) | 5 test files, 58 tests passed |
| `npm run build` (in `web/`) | built (JS 328 kB, 103 kB gzipped); bundle secret scan passed (4 configured values checked) |
| `scripts/vapi-fixtures/check-pii.sh` | no personal information or secrets in 17 fixtures |

Measured Vapi cost: ≈ $0.063/min (docs/cost-assumptions.md). Re-run this gate if anything changes after the task 10.2
calls.

**Re-run 2026-11-08**, after the fixes from the first 10.2 run (negation and the "coming out of an outlet" rule in the
safety screen, the tool-call log, the date and two new rules in the prompt): `dotnet build` 0 warnings, 0 errors;
`dotnet test` 846 passed, 0 failed, 0 skipped; `npm run lint` no problems; `npm test` 58 passed; `npm run build` built,
secret scan passed; fixture PII check clean; `openspec validate` valid.

