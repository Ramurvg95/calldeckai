# DispatchAI: notes for Claude Code

AI phone receptionist SaaS for plumbing, HVAC and electrical businesses. Stack: .NET 10 modular monolith, DynamoDB,
AWS Lambda (planned pilot), Vapi for voice, React dashboard (planned).

The plan lives in OpenSpec: `openspec/changes/mvp-first-call-journey/` (proposal, specs, design D1–D17, tasks.md).
Docs: `docs/` (local-development, architecture, adr/, telephony, cost-assumptions).

## How the owner wants to work

- **Spec-driven.** Implement tasks from `tasks.md` via the OpenSpec apply workflow, **one task at a time**, then stop
  and wait for the owner's approval before starting the next task.
- **For every task, explain:** what, why, where (files), how it works, trade-offs, testing, AWS/cost impact, and the
  next step. The owner is an intermediate developer who is learning the stack.
- **Never claim untested results.** Report the commands run and their real output.
- **Prove that tests can fail:** break the code on purpose, watch the tests fail, then restore it.
- **Run the real commands too,** not only the tests; a test passing has hidden a broken command before.
- **Mark a task `[x]` only when it is verified.** Find its line with
  `openspec instructions apply --change mvp-first-call-journey --json`.
- **Ask before doing anything material:** no AWS resources, no `git push`, no commit, no deleting files without
  explicit approval.
- **The GitHub repository (`manjuhamps/dispatch-ai`) is PUBLIC.** Never commit the private reference files (the
  "AI Voice Dispatcher" deck PDF, `gemini-code-*`); they are git-ignored. Work on branch
  `mvp-first-call-journey-full` (chosen by the owner on 2026-10-30; see Status).

## Commands (bash, inside WSL)

```bash
dotnet build DispatchAi.slnx                       # warnings are errors
dotnet test --solution DispatchAi.slnx             # Microsoft.Testing.Platform mode: --solution/--project required
dotnet test --project tests/DispatchAi.IntegrationTests -- --filter-class '*SomeTests'

# DynamoDB Local is needed by the integration tests (they fail fast with instructions if it is not running).
cd ~/tools/dynamodb-local && java -Djava.library.path=./DynamoDBLocal_lib -jar DynamoDBLocal.jar -inMemory -sharedDb -port 8000 -disableTelemetry

dotnet run --project src/DispatchAi.Api -- init-table      # create the dispatch-local table (idempotent)
dotnet run --project src/DispatchAi.Api -- seed            # demo tenant from seed/demo-tenant.json (idempotent)
dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099
cloudflared tunnel --no-autoupdate --url http://127.0.0.1:5099   # only while testing live calls; new URL each time

cd web && npm ci && npm run build && npm run lint && npm test    # build includes the bundle secret scan
```

OpenSpec CLI and Node come from nvm (`source ~/.bashrc`). Set `OPENSPEC_TELEMETRY=0` to silence the notice.
`dotnet user-jwts create --name demo-owner --project src/DispatchAi.Api --output token` gives a dashboard token.

## Code rules (enforced by architecture tests)

- **The tenant comes only from `ITenantContext`.** No store method takes a tenant id.
- **Only `TenantScopedTable` and `PlatformTable` (both derive from `GuardedTable`) touch DynamoDB.** They check
  every key before sending a request. `DispatchTable.EnsureCreatedAsync` and `DynamoDbLocal` take the client as a
  parameter rather than injecting it.
- **Queries must use `PK = :pk` or `GSI1PK = :pk`, and updates may not set `GSI1PK`.** The guard depends on both.
- **Domain and Application never reference the AWS SDK or ASP.NET Core.**
- **xUnit v3.** Pass `TestContext.Current.CancellationToken` to async calls.
- **No production code names a trade** (a test enforces it): trades are data in `workflows/trades/`.

## Status (2026-10-30)

- **Branch `mvp-first-call-journey-full`: 52/59 tasks.** M0, M1, M3, M4, M5, M7 and M8 complete; M2 except owner task 3.6; M6 tasks 7.1–7.3. This work was built in the old Windows copy and committed here. Branch `mvp-first-call-journey`
  (`8a533fd`) holds a separate, earlier M0+M1 implementation and is kept only for comparison.
- **Next: task 7.4**, `check_availability`, `book_appointment` and `capture_lead` as `IVapiTool`s (pattern:
  `IntakeUpdateTool` in `src/DispatchAi.Api/Webhooks/Tools/`, registered in `DispatchAiApp`), plus the `life_safety`
  lead from caller ID on escalation. Tools run in `VapiToolDispatcher`: one result per call, result XOR error, HTTP
  200, `Vapi:ToolBudgetMilliseconds` (4 s) per tool, then the tool's `Fallback`. Arguments: `ToolArguments` (D9 shapes,
  capped, E.164; "true"/"false" become booleans). `intake_update` screens for safety before touching storage. The
  assistant is built from `workflows/prompts/assistant.v1.md` (`AssistantPromptBuilder`, `VapiAssistantBuilder`); its
  tools call `{Vapi:PublicBaseUrl}/webhooks/vapi`, so start the tunnel first and pass its address to the API
  (docs/local-development.md section 7). Contract tests run over every fixture in
  `tests/DispatchAi.IntegrationTests/Fixtures/vapi/` (sanitised real payloads; Vapi facts in design.md D2). New
  fixtures: `scripts/vapi-fixtures/sanitize.ts`, then `scripts/vapi-fixtures/check-pii.sh`. Raw captures in
  `captures/` contain caller data and the webhook secret: never commit or paste them.
- **Integration tests and hosts:** each `WithWebHostBuilder` host watches its config files, and WSL allows 128
  inotify instances. Share hosts in a class fixture (see `VapiFixtureContractTests.Hosts`) instead of one per test case.
- **Open items for the owner:**
  - Decide which branch to keep, and when to push (nothing has been pushed).
  - Make the GitHub repository private (owner doing this, 2026-10-30).
  - Delete the outdated Windows copy `C:\GIT\dispatch-ai` once working from WSL. The backup is in
    `C:\GIT\dispatch-ai-backup\`.
  - Change the Ubuntu password (`passwd`).
  - Task 3.6: owner review of the safety scripts (`docs/safety-policy.md`).
- **Design note for task 6.6:** a conversation is created with two sequential conditional writes (platform `CALL#`,
  then tenant `CONV#`), not one transaction, because neither guarded table may write the other's items; a retry
  completes a half-done create (`DynamoConversationStore.GetOrCreateAsync`).
