# ADR 0005: Shared-secret webhook authentication, plus idempotency

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D5

## Context

The webhook is a public HTTPS endpoint that can create bookings and leads. It must reject anything that isn't
from Vapi, and repeated or replayed deliveries must not create duplicate records.

## Decision

- Vapi sends a shared secret in the `X-Vapi-Secret` header, through a Bearer Token custom credential with no
  prefix.
- The API compares it with `CryptographicOperations.FixedTimeEquals`, so comparison time reveals nothing about
  the secret. It accepts a **current** and a **previous** secret, so the secret can be rotated without downtime.
- Requests that fail authentication get 401 before the body is read.
- Replays are made harmless by idempotency keys: the tool-call id and the provider call id.
- The secret lives in .NET User Secrets locally, and in an SSM Parameter Store SecureString in AWS. It is never
  stored in `appsettings*.json` and never logged.

## Alternatives considered

- **An HMAC signature with a timestamp.** Stronger: it proves the body wasn't altered and resists replays. But
  Vapi configures it only on saved credentials, and our transient assistant's tools can carry only static
  headers (ADR 0004), so HMAC can't cover them. To be revisited for the org-level server URL.
- **OAuth 2.0 client credentials.** This needs a token endpoint we don't have yet.
- **Allowing only Vapi's IP addresses.** Vapi's source IPs are not documented as stable (unverified), and an IP
  allow-list doesn't authenticate the payload.

## Consequences

- Simple to implement and test: the specs cover a missing secret, a wrong secret and the previous secret.
- Duplicate deliveries return the original result instead of creating new records.
- If the secret leaks, rotating it is a configuration change.
