# ADR 0011: Staged hosting strategy (local, then Lambda pilot, then re-evaluate)

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D11 (replaces the earlier "Fargate recommended")

## Context

With no customers, the pilot should cost about $0 per month when idle. Vapi webhooks have hard deadlines
(7.5 s for `assistant-request`), so cold starts matter. The project constraints exclude ECS, EC2, NAT gateways,
load balancers and provisioned concurrency in the pilot without a documented requirement.

## Decision

- **Stage 1 (this change): local.** Kestrel, the Vite dev server and DynamoDB Local; a development tunnel only for
  live Vapi calls. AWS cost: **$0**.
- **Stage 2 (change `deploy-aws-pilot`, separate approval): AWS pilot.** The same build on one Lambda function
  (.NET 10 managed runtime, arm64, 1024 MB, 10 s timeout, reserved concurrency ≈ 20 as a cost and abuse cap) behind
  API Gateway **HTTP API**, using `AddAWSLambdaHosting(LambdaEventSource.HttpApi)`. DynamoDB on-demand, SSM
  Parameter Store, Cognito Lite, S3 + CloudFront, CloudWatch with 14-day retention. No VPC. Expected AWS total
  ≈ $0–3/mo at pilot volume; Vapi usage dominates.
- **Stage 3: production.** Compare Lambda, ECS Fargate and EC2 again using measured data (calls per day, peak
  concurrency, p95 latency, error rate, AWS cost per tenant). No option is assumed; the result is a new ADR.

Cold starts: no VPC (no ENI delay), no EF Core, no database connections at startup, definitions loaded once,
ReadyToRun. The offline Lambda test records the time to the first request; Stage 2 measures real p50/p95.

## Alternatives considered

- **ECS Fargate from the start** (earlier draft). Always-on task cost plus an ALB (or API Gateway VPC link), and
  usually a NAT gateway, before any revenue.
- **EC2 instance.** Cheapest always-on compute, but still fixed cost, plus patching and availability work.
- **Lambda with provisioned concurrency.** Removes cold starts, but has a fixed cost ($0.0000041667 per GB-s,
  verified) and cannot be combined with SnapStart. Not used.
- **If cold starts prove too slow:** SnapStart (about $3.90/mo cache cost at 1 GB) or a scheduled warm-up ping
  (roughly free, not guaranteed under concurrent calls). Chosen only from measurements.

## Consequences

- The API must stay Lambda-compatible; LambdaTests send API Gateway v2 events to the entry point to prove it.
- Nothing is deployed to AWS in this change.
- **Stage 2 is defined (change `deploy-aws-pilot`, 2026-11-13):**
  - the stack is `infra/DispatchAi.Infra` (CDK in C#), with its template tests in `tests/DispatchAi.Infra.Tests`;
  - the app gains the `Pilot` environment, with secrets read from SSM Parameter Store;
  - the dashboard signs in with Cognito's hosted page.

  How to deploy, the costs and the teardown: [aws-pilot.md](../aws-pilot.md). Each deploy is the owner's step.
