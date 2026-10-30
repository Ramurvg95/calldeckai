# ADR 0012: Dashboard authentication with JWT bearer and memberships

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D12

## Context

Business users see their own tenant's conversations in the dashboard. Tenant identity must come from authenticated
context (ADR 0006). Self-service sign-up and invitations are out of scope for the MVP.

## Decision

- `/api/*` requires a JWT bearer token. Locally, `dotnet user-jwts` issues development tokens; in Stage 2, a Cognito
  user pool does, validated both by the API Gateway JWT authorizer and by the app.
- The `sub` claim maps to a user; the user's membership (`USER#{sub}` / `MEMBER#{tenantId}`) decides the tenant.
- `X-Tenant-Id` is only a selector for users with several memberships, and is always checked against them. A tenant
  id in the query string is ignored.
- No token → 401. Valid token without membership → 403. Another tenant's record → 404.

## Alternatives considered

- **Tenant id as a claim in the token.** Simpler lookup, but a stale token would keep access after membership is
  removed, and Cognito custom claims need extra setup.
- **Session cookies with server-side sessions.** Needs session storage and CSRF protection; a stateless bearer token
  fits Lambda better.
- **A third-party identity provider (Auth0, Clerk).** Another paid dependency; Cognito Lite is ≈ $0 at pilot scale
  (unverified) and stays inside AWS.

## Consequences

- The same middleware runs locally and in Lambda; only the token issuer changes.
- The development sign-in page in the dashboard accepts a `user-jwts` token and is disabled outside Development.
