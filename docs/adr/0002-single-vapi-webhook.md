# ADR 0002: A single Vapi webhook routed by message type

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D2

## Context

Vapi sends every server event (assistant requests, tool calls, end-of-call reports and informational events) to the
server URL configured on the assistant. Only `assistant-request`, `tool-calls`, `transfer-destination-request` and
`knowledge-base-request` expect a response (verified 2026-10-27, docs.vapi.ai/server-url/events).
`assistant-request` must complete within 7.5 s end to end; Vapi recommends staying under about 6 s.

## Decision

One endpoint, `POST /webhooks/vapi`. It authenticates the request (ADR 0005), reads `message.type`, deserialises the
body into a typed DTO for that type and dispatches it:

- `assistant-request` → `AssistantBuilder` (ADR 0004);
- `tool-calls` → `ToolDispatcher` (ADR 0009);
- `end-of-call-report` → conversation ingestion;
- any other type → HTTP 200 with `{}`.

The per-call assistant subscribes only to the `serverMessages` the backend uses, so we don't pay for Lambda
invocations on events we would ignore.

Several payload details are **unverified** until real payloads are captured in task 6.3: the paths of the phone-number
id, call id and customer number; whether tool arguments arrive as an object or a string; the default tool timeout; and
the exact shape of a transient assistant. No handler code relies on them before then.

## Alternatives considered

- **One endpoint per message type** (for example `/webhooks/vapi/tool-calls`). Vapi assigns server URLs per
  assistant and per tool, so this is possible, but it multiplies the URLs to configure and authenticate for no gain:
  the router is a single `switch`.
- **Vapi Workflows or Vapi-hosted tools**, so that Vapi calls fewer of our endpoints. Rejected because business rules
  would then live in Vapi (see ADR 0004 and ADR 0015).

## Consequences

- One place applies authentication, size limits, rate limits and logging scope to all Vapi traffic.
- DTOs tolerate unknown fields, so Vapi adding fields does not break us.
- Contract tests run over sanitised captured payloads (task 6.5).
