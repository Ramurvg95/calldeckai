# Proposal: Safe error responses

## Why

On 2026-11-11 a local test request hit an unhandled error: the table name setting was empty. In Development, ASP.NET
Core adds its developer exception page automatically. That page answered with the exception and **every request
header, including `X-Vapi-Secret`**, so the webhook secret reached the session output (recorded in `business-types`'
verification record; the secret was rotated).

The request log already redacts that header, but the error page does not. A response must never repeat a credential,
in any environment.

## What Changes

- **One generic answer for unhandled errors, in every environment, Development included:** 500 with problem details,
  "An unexpected error occurred." The answer has no exception text, no stack trace and no headers.
- **The exception is logged** (type and message, as today) with the method and path. Headers and bodies are never
  logged, so the existing redaction stays the only header logging.

## Capabilities

### New Capabilities

- `safe-error-responses`: what an unhandled error returns, and what it never contains.

### Modified Capabilities

None.

## Out of scope

Changing how known errors (400, 401, 403, 404, 409) are answered.

## Impact

- **Code:** `DispatchAiApp`, one exception handler early in the pipeline.
- **Tests:** an API test that forces an unhandled error with the secret and a bearer token in the request, and checks
  that neither appears in the response.
- **Cost:** none.
