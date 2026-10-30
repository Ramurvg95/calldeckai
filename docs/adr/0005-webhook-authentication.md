# ADR 0005: Webhook authentication with a shared secret header

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D5

## Context

`POST /webhooks/vapi` is reachable from the public internet (through a tunnel in Stage 1, API Gateway in Stage 2).
Anyone who finds it could otherwise fetch assistants, book appointments or create leads.

## Decision

- Vapi sends a shared secret in the `X-Vapi-Secret` header (set through `server.headers`, ADR 0004).
- The backend compares it in **constant time** and accepts both the current and the previous secret, so the secret
  can be rotated without dropped calls.
- Replays are made harmless by idempotency keys: the tool-call id and the provider call id (ADR 0009).
- Storage of the secret:
  - **Stage 1:** .NET User Secrets.
  - **Stage 2:** an **SSM Parameter Store SecureString**, read once at cold start and cached for the life of the
    Lambda instance.

## Alternatives considered

- **AWS Secrets Manager instead of Parameter Store.** Built-in rotation, but one static secret doesn't need rotation
  automation, and Secrets Manager costs about $0.40 per secret per month while standard parameters have no charge
  (prices from memory, **unverified**; tracked in `docs/cost-assumptions.md`).
- **HMAC request signatures or OAuth credentials from Vapi.** Vapi's org credentials apply only to saved server URLs,
  not to the transient assistant we build per call (ADR 0004), so the header is the mechanism that works here.
- **IP allow-listing Vapi.** Vapi does not publish a stable address range we could rely on (unverified), and it would
  not protect against anyone else sharing that infrastructure.

## Consequences

- A leaked secret allows calls into the webhook until rotated; rotation is a two-step change (add new, remove old).
- Unauthenticated requests get 401 before any body parsing, which the Lambda tests check.
