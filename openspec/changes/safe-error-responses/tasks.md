# Tasks

- [x] 1.1 Add the exception handler (E1). Verify: API tests for "Webhook secret not echoed" and "Bearer token not
  echoed" (a Development host with the table name empty), shown to fail without the handler; the full suite passes.
- [x] 1.2 Run the real command: the API with the table name empty, one webhook request with a dummy secret. Verify: the
  response is the generic 500 and has no headers; the result is recorded.

## Verification record

- 2026-11-11:
  - Both API tests failed without the handler. The bearer-token test found the token echoed back.
  - With the handler, both pass, and `dotnet test` passes 1339/1339 with 0 build warnings.
- Real command:
  - The API with `DynamoDb:TableName` empty and a dummy webhook secret.
  - One webhook request gave 500 `{"title":"An unexpected error occurred."}`.
  - The dummy secret appeared 0 times in the response and 0 times in the log, and no header names were in the
    response.

