# ADR 0014: Observability

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D14 (CloudWatch is configured in Stage 2)

## Context

Call problems must be diagnosable after the fact, but logs must not leak callers' personal information, and the
pilot must stay close to $0 fixed cost.

## Decision

- Structured JSON logs through the built-in `Microsoft.Extensions.Logging`, with a scope of `vapiCallId`,
  `tenantId` and `messageType` on every webhook request.
- Phone numbers are masked; transcripts and answers are never logged.
- `/health` reports whether the workflow and safety definitions have loaded.
- Stage 2: CloudWatch Logs with 14-day retention and 3 alarms (5xx, Lambda errors, throttles).

## Alternatives considered

- **A third-party APM or log service (Datadog, New Relic, Seq).** Better search and dashboards, but a recurring fee
  and another place personal information could leak.
- **OpenTelemetry with AWS X-Ray tracing from the start.** Useful once there are several services; with one Lambda
  and one table, structured logs with a call-id scope answer the same questions. Can be added later without code
  restructuring.
- **Unstructured text logs.** Free, but hard to query in CloudWatch Logs Insights.

## Consequences

- A log-capture test checks that no personal information is written (task 8.2).
- Debugging relies on correlating by `vapiCallId`; there are no distributed traces in the MVP.
