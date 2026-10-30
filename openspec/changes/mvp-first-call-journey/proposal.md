# Proposal: MVP first call journey

## Why

Plumbing, HVAC and electrical businesses miss many inbound calls because their technicians are working in the field, and callers who reach voicemail tend to call a competitor. This repository is empty and we have no customers yet. We therefore need one complete, testable path that has almost no fixed infrastructure cost: a caller phones a business, an AI receptionist runs that trade's own intake, screens for danger, books a job or captures a lead through our backend, and the owner sees a structured summary in a dashboard.

## What Changes

- Create a .NET 10 modular-monolith backend (ASP.NET Core). The same build runs locally on Kestrel and on AWS Lambda behind API Gateway.
- Store data in **Amazon DynamoDB**, accessed through ports (interfaces) that each cover one part of the domain, such as bookings or leads. DynamoDB Local is used for development and tests. design.md D7 records the comparison with RDS.
- Add a **data-driven trade intake model** with separate workflows for plumbing, HVAC and electrical. Each workflow defines:
  - problem categories, initial questions and conditional follow-up questions;
  - required and optional answers;
  - urgency rules;
  - lead and booking requirements;
  - handoff behaviour;
  - a structured summary.

  Tenants can turn trades and categories on or off and set their own booking requirements, within limits the platform enforces. A new trade is a new definition file, not new orchestration code.
- Add a **deterministic intake engine** in the backend. On each turn it chooses the single next question, skips questions that are already answered, detects contradictions and uncertain answers, and builds the summary for the technician.
- Add **platform-owned safety rules** that tenants cannot override. They detect life-safety indicators (fire, smoke, gas smell, suspected carbon monoxide, electric shock, exposed live wiring, sparking or burning). When one is detected, the assistant gives a fixed safety script, routine qualification and booking stop, and the call is flagged for review.
- Add a single authenticated Vapi webhook that handles three messages:
  - `assistant-request`: builds the assistant for the tenant that owns the dialled number;
  - `tool-calls`: runs `intake_update`, `check_availability`, `book_appointment` and `capture_lead`;
  - `end-of-call-report`: stores the call record.

  Tool calls are idempotent and degrade safely when something fails.
- Add internal scheduling that guarantees, through atomic conditional writes, that a slot can never be double-booked, including when two bookings arrive at the same time.
- Add a dashboard API and a minimal React dashboard that show conversations, outcomes, intake summaries and safety flags. Access is limited to each user's own tenant.
- Add a seed command that configures a demo tenant from a version-controlled file, including its trades.
- Add a cost and eligibility document for AWS and Vapi. It separates free-tier eligibility from ongoing prices and records the date each figure was verified.

## Out of scope

- **Deploying to AWS.** This moves to the follow-up change `deploy-aws-pilot` (Stage 2: Lambda, API Gateway HTTP API, DynamoDB, Cognito, Parameter Store and CloudWatch). This change only makes the API Lambda-compatible and proves that with offline tests.
- **Twilio and every other external telephony or messaging provider.** This includes SMS, outbound calls, number import and porting, and live call transfer.
- Stripe billing, external calendars and CRM integrations.
- Call recording. Recording stays off.
- Notifying the business of urgent leads in real time (SMS, email or push). In the MVP they appear only in the dashboard; see the design risks.
- A dashboard editor for settings and workflows. In the MVP, configuration comes from the seed file and the platform definition files.
- Metrics and conversion dashboards, self-service sign-up, user invitations and multi-location businesses.
- Trades other than plumbing, HVAC and electrical.

## Capabilities

### New Capabilities

- `tenancy`: how every request and record is bound to one tenant, and how cross-tenant access is prevented.
- `business-profile`: each business's approved facts, its enabled trades, its service area and its phone-number assignment.
- `trade-intake`: the data-driven workflow definitions for each trade, the tenant's configuration of them, and the turn-by-turn behaviour of the intake engine, including the structured service summary.
- `call-safety`: the platform-owned rules for detecting danger, escalating, and stopping routine handling. Tenants cannot override them.
- `voice-agent-integration`: the Vapi webhook boundary: authentication, routing, assistant construction, the tool contract, idempotency and failure handling.
- `scheduling`: availability, booking requirements and conflict-free booking.
- `lead-capture`: storing the caller's contact details and service need when no booking is made.
- `conversation-history`: call records, outcomes, transcripts, and authorised retrieval of them.
- `dashboard-web`: the business-facing web UI.
- `platform-operations`: running both locally and on Lambda, local development without paid AWS services, and documented cost and eligibility assumptions.

### Modified Capabilities

None. No main specs exist yet.

## Impact

- **New code:** `src/` (Api, Application, Domain, Infrastructure), `tests/`, `web/`, `workflows/` (platform trade and safety definitions), `seed/` and `docs/`.
- **New dependencies:**
  - ASP.NET Core 10
  - `Amazon.Lambda.AspNetCoreServer.Hosting`
  - `AWSSDK.DynamoDBv2`
  - xUnit
  - `libphonenumber-csharp`
  - React, Vite, Tailwind and Vitest

  Each is added in the task that first needs it.
- **Developer tooling:** a Java 17+ runtime is needed for DynamoDB Local. Docker Desktop is an optional alternative. A tunnel tool is needed for live Vapi tests.
- **External accounts:** a Vapi account and its one free inbound number. Twilio is not needed.
- **Cost:** this change uses no AWS resources. Vapi usage is billed per minute for live test calls, and the free number does not make the AI conversation free.
- **Existing files:** `README.md` and `.gitignore` will be extended. The PDF and the `gemini-code-*` reference documents are left untouched.
