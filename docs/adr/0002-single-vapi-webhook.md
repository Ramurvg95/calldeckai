# ADR 0002: One Vapi webhook, routed by message type

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D2

## Context

Vapi sends several kinds of server messages, and each kind has its own payload shape. Three of them matter to the
MVP: `assistant-request`, `tool-calls` and `end-of-call-report`.

Verified 2026-10-28 (docs.vapi.ai/server-url/events, docs.vapi.ai/tools/custom-tools):

- `assistant-request` must be answered within 7.5 seconds end to end.
- Tool responses must always return HTTP 200, with
  `{ "results": [ { "toolCallId", "result" | "error" } ] }` containing flat strings.

## Decision

Expose a single endpoint, `POST /webhooks/vapi`. It reads `message.type`, deserialises the body into a typed DTO
for that type, and dispatches it to a handler. Each tool's `server.url` points at the same endpoint. Any message
type we don't handle gets `200 {}`, with no side effects.

## Alternatives considered

- **One endpoint per message type or per tool.** More URLs to configure in Vapi, and authentication, size limits
  and rate limits repeated in each place.
- **One DTO for every message.** Vapi documents a different payload for each type, so a single model would be
  brittle and mostly nullable.

## Consequences

- Authentication, body-size limits, rate limiting and logging are enforced in one place.
- Contract tests run against sanitised payloads captured from real calls.
- Some field paths (the phone-number id, how tool arguments are encoded, the default tool timeout) are still
  unverified. Milestone M5 captures real payloads before any code depends on them.
