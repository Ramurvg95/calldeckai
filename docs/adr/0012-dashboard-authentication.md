# ADR 0012: JWT bearer authentication for the dashboard

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D12

## Context

Business users sign in to see their own tenant's calls. AWS resources should not be created before Stage 2, yet
local development needs realistic authentication.

## Decision

- The API validates JWT bearer tokens using ASP.NET Core `JwtBearer`, with the authority and audience taken from
  configuration.
- **Locally**, `dotnet user-jwts` (part of the .NET SDK) issues signed development tokens. The web app has a
  sign-in page that works only in development.
- **In Stage 2**, a Cognito user pool with the Hosted UI issues the tokens. Only configuration and the web sign-in
  adapter change.
- The JWT `sub` claim maps to a user, and the user's **membership** decides the tenant. `X-Tenant-Id` is only a
  selector for users with several memberships, and it is always checked against them.

## Alternatives considered

- **Cognito from day one.** Creates AWS resources before they're needed.
- **ASP.NET Core Identity with cookies.** We'd have to build password storage, reset and lockout ourselves, all
  of which Cognito provides.
- **No authentication during the MVP.** Tenant isolation could not be tested properly.

## Consequences

- Tests cover a missing token (401), no membership (403) and a tenant id in the query string (ignored).
- Moving to Cognito is a configuration change plus a small web adapter.
