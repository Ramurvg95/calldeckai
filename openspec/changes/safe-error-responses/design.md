# Design: Safe error responses

## Context

`WebApplication` adds the developer exception page automatically in Development, outermost in the pipeline. The
pipeline is: HTTP logging (which redacts headers outside its allow-list), authentication, the rate limiter,
authorization, then the endpoints.

## Decisions

### E1. An exception handler inside the developer page

- **The handler:** `app.UseExceptionHandler` with our own handler, added right after `UseHttpLogging`. Because it is
  inside the automatically added developer page, it catches every endpoint exception first, so the developer page
  never sees one.
- **The response:** the handler writes `Results.Problem(statusCode: 500, title: "An unexpected error occurred.")`.
  Requests to `/webhooks/vapi` get the same answer. Vapi treats any non-200 as a failed request, and that is
  unchanged.
- **Logging:** the exception handler middleware already logs the unhandled exception. The handler adds a line:
  "Unhandled {ExceptionType} on {Method} {Path}".

*Alternative:* turning the developer page off by setting the environment differently. Rejected: Development behaviour
(user-jwts, seed commands) depends on the environment name.

## Risks / Trade-offs

- **[Less detail while developing]** → The exception and its stack trace are still in the console log, where they
  belong.
