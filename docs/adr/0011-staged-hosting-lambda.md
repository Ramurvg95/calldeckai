# ADR 0011: Staged hosting: local, then Lambda, then re-evaluate

- **Status:** Accepted, 2026-10-28. Stage 2 needs separate approval through the `deploy-aws-pilot` change.
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D11

## Context

There are no customers, so fixed monthly cost should be close to zero. Live calls are latency-sensitive: Vapi
allows 7.5 seconds for `assistant-request`, and dead air on a tool call is noticeable.

## Decision

1. **Stage 1 (now): local.** The API, dashboard and DynamoDB Local run in WSL; a tunnel is used only for live
   Vapi calls. AWS cost is $0.
2. **Stage 2 (pilot):** the same build on **AWS Lambda** (.NET 10 managed runtime, arm64, 1024 MB) behind an
   **API Gateway HTTP API**, with DynamoDB, Cognito, SSM Parameter Store and CloudWatch. It has no NAT gateway,
   load balancer, ECS, EC2, RDS or provisioned concurrency. Expected AWS cost is about $0–3/month at pilot volume
   (an estimate, to be verified in `cost-assumptions.md`).
3. **Stage 3:** compare Lambda, ECS Fargate and EC2 again, using measured call volume, concurrency, latency,
   reliability and cost per customer.

The app becomes Lambda-capable through `AddAWSLambdaHosting(LambdaEventSource.HttpApi)`, which does nothing
outside Lambda.

## Alternatives considered

- **ECS Fargate with an Application Load Balancer.** No cold starts, but about $35–45/month fixed (estimate)
  before any customer.
- **EC2.** Always-on cost plus patching, and not automatically the cheapest next step.
- **Lambda Function URLs instead of API Gateway.** Free, but no JWT authorizer or route-level throttling.
- **Provisioned concurrency.** It removes cold starts, but it's a fixed cost
  ($0.0000041667 per GB-second, verified) and can't be combined with SnapStart.

## Consequences

- Cold starts are possible. Tests offline estimate the time to the first request (about 117 ms in-process); real
  cold and warm p50/p95 are measured in Stage 2. If needed, SnapStart (about $3.90/month at 1 GB, verified pricing
  model) or a scheduled warm-up ping are available.
- Running outside a VPC is only possible because of the DynamoDB decision (ADR 0007).
- Choosing a Stage 3 platform needs real measurements, not assumptions.
