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

- **Branch `mvp-first-call-journey-full`: 57/59 tasks.** M0, M1, M3, M4, M5, M7 and M8 complete; M2 except owner task 3.6; M6 complete; M9 tasks 10.1 and 10.3. This work was built in the old Windows copy and committed here. Branch `mvp-first-call-journey`
  (`8a533fd`) holds a separate, earlier M0+M1 implementation and is kept only for comparison.
- **Next: task 10.2** (the owner's five real calls, docs/manual-e2e-test.md; the scripts are also checked automatically by
  `ManualCallScriptTests`). Record per-turn latency, prompt tuning and Vapi's billed cost per minute, update
  docs/cost-assumptions.md, and re-run the 10.3 gate (tasks.md, "Verification record") if code changed.
  **10.2 run 1 (2026-11-06)** found five problems (docs/manual-e2e-test.md, findings); fixed since: tool-call logging,
  negation in the safety screen, today's date in the prompt, a "coming out of an outlet" arcing rule and two prompt rules
  (2026-11-08; the safety changes are for the owner's review, task 3.6). **Next: run the five calls again** and read
  the new `Tool … in … ms` log lines (they explain call 1's lost gate-code answer and give per-turn latency).
  **Pending in the pipeline (owner, 2026-11-02):** one more real call 1 (leak, booking) to confirm the fixes from
  calls 2 and 3 (one booking per call, placeholder names rejected, `endCallPhrases`, grounding of "no"/spoken digits);
  findings so far are in docs/manual-e2e-test.md. Also open: silence after short answers and slow turns (Vapi
  transcriber/speaking settings and fewer tool round trips, design D15), not yet investigated.
- **Change `google-calendar-booking` (2026-11-09): 16/17 tasks.** Calendar port, fake and Google adapters, connection
  flow, availability from the connected calendar, bookings written into it, dashboard Calendar page, docs
  (docs/google-calendar.md). Open: task 6.2 (owner creates the Google Cloud project, then a real booking). Archive it
  only after `mvp-first-call-journey`. Local try-out without Google: `--Calendar:Provider=fake`.
- **Change `urgent-lead-notifications` (2026-11-09): 14/14 tasks.** Safety, urgent-booking and urgent-callback emails
  to the business's `notificationEmails`, at most once per call and kind (`NOTIFY#` records with a lease), retried at
  later tool calls and the end-of-call report; status on the call page, banner without an address; senders `folder`
  (`dotnet run` launch profile; files in `src/DispatchAi.Api/outbox/`, git-ignored, caller PII), `ses` (Stage 2, not
  set up) and `fake` (tests). docs/notifications.md. Gate 2026-11-09: build 0 warnings, 1008 .NET tests, lint, 74
  Vitest tests, web build and secret scan pass. Archive after `mvp-first-call-journey`.
- **Change `live-transfer` (2026-11-09): 9/10 tasks.** `transfer_to_person` tool: backend rules (safety, once per
  call, transfer number, transfer hours in the business's time zone), callback lead and `transfer_requested` alert
  first, then a POST to Vapi's control URL (HTTPS on `Vapi:ControlUrlHostSuffix` only, 1.5 s; never logged or
  stored). Outcome from the ended reason; "Asked for a person" on the call page. docs/live-transfer.md. Gate
  2026-11-09: 1069 .NET tests, lint, 79 Vitest tests, web build pass. Open: owner task 4.2 (real call; does the free
  Vapi number transfer?). Real phone numbers only in `seed/*.local.json` (git-ignored).
- **Change `caller-confirmations` (2026-11-09): 9/10 tasks.** With consent (`textConfirmation: true` only), booking
  and callback confirmation texts to the caller, composed by the backend (GSM-7, at most 2 segments, the dialled number
  as the business number), through the same at-most-once records as the alerts (kinds sent in parallel); platform
  opt-out list (`OPTOUT#`); "Texts to the caller" on the call page. Senders `folder` (`dotnet run`), `twilio` (not set
  up), `fake`. docs/caller-confirmations.md. Gate 2026-11-09: 1122 .NET tests, lint, 81 Vitest tests, web build pass.
  Open: owner task 4.3 (Twilio number, A2P 10DLC, one real text; consent is a legal check for the owner).
- **Change `smoother-call-turns` (2026-11-09): 11/12 tasks.** The assistant now sets Deepgram Nova-3 (en-US,
  endpointing 300 ms, key terms: `keyTerms` in the safety rules file plus trade words), per-tool start/delayed
  messages (none for `intake_update`), a `customer.speech.timeout` "Are you still there?" hook and an explicit
  `startSpeakingPlan`, all under `Vapi:Assistant` and validated at startup. Turn timing from `artifact.performanceMetrics`
  is stored on the call (unmeasured = unknown, not 0), logged, and shown as "Call timing". The assistant JSON validates
  against Vapi's published schema (after three schema quirks). Gate 2026-11-09: 1172 .NET tests, lint, 83 Vitest
  tests, web build pass. Open: task 4.3 (one real call first: Vapi accepts it, empty start message, cost of Nova-3).
- **Change `call-flow-fixes` (2026-11-10): 7/8 tasks.** From run 2's findings: one callback request per call (a later
  `capture_lead` updates it via `ILeadStore.ReplaceAsync`; consent is kept and a `no_consent` text can be retaken); a
  phone with no digits means the caller ID; open questions treat "no" as complete; choice options named in the
  caller's sentence are recorded (`StatedAnswers`: adjacent words, plurals, negation, repeated so one answer can
  unlock the next question); next steps (with the text question) in `complete` and `check_availability` results; an
  unconfigured calendar provider is unavailable and logged, never marked "reconnect needed". Gate 2026-11-10: 1209 .NET
  tests, lint, 83 Vitest tests, web build pass. Open: task 4.2 (repeat run 2's calls 0-2).
- **Change `dashboard-redesign` (2026-11-10): 13/13 tasks.** Design tokens in `web/src/index.css` (contrast-tested),
  shared components in `web/src/components/`, an app shell (sidebar / phone menu), overview at `/` (`GET /api/overview`:
  week and today figures, calls per day, follow-up, latest calls), the call list at `/calls` with search and filters
  in the address (`q`, `outcome`, `urgency`, `safety`, `from`, `to`; capped scan), a two-column call detail, and
  restyled sign-in and calendar. No UI library, icon package or web font; the bundle scan also rejects third-party
  assets. Gate 2026-11-10: 1228 .NET tests, lint, 129 Vitest tests, web build pass. Owner reviewed 2026-11-10: looks
  good for now; refinements later. Do not run `npx` for unpinned tools (Prettier was fetched by mistake once).
- **Change `business-settings` (2026-11-10): 8/9 tasks (open: 4.2, owner hears the new greeting on a call).**
  Settings page at `/settings` (`GET`/`PUT /api/settings`, `BusinessSettingsService`). The profile item has
  `Version`/`UpdatedAtUtc`/`UpdatedBy` and a conditional replace (409 on a stale version). `seed` overwrites and
  bumps the version. The greeting preview comes from `AssistantPromptBuilder.SpokenGreeting`, mirrored in
  `web/src/settings/form.ts`. Saves log field names only. Gate 2026-11-10: 1248 .NET tests, lint, 162 Vitest tests,
  web build pass. Integration test classes that build a web host should share one per class (inotify limit 128 in
  WSL). After break proofs, rebuild before any `--no-build` run.
- **Change `tenant-onboarding` (2026-11-11): 13/14 tasks (open: 6.2, the owner runs the flow in the browser).**
  - **Admins:** `grant-admin`/`revoke-admin` (Development only) and `/admin`: create a business, edit its settings
    and phone number, invite people.
  - **Invitations:** `/join?code=`. 256-bit codes, only their SHA-256 stored; one use, 7 days, resend and revoke; a
    verified email must match; 10 a minute per user.
  - **Roles:** owner and staff, with `OwnerOnly` on settings saves, calendar changes and team changes. `/team` for
    owners; the last owner is guarded by `OwnerCount` in `REGISTRY#TENANTS`.
  - **Session:** `/api/session` needs no membership. Sign-in uses it, and the shell starts from it, with a switcher
    for several businesses.
  - **Storage:** the business-side items (`TENANT#`, `INVITE#`, `REGISTRY#`) are platform items, keyed from the
    tenant context.
  - **Login provider:** still to be chosen. `Invitations:AllowUnverifiedEmail` is Development only.
  - **Gate 2026-11-11:** 1314 .NET tests, lint, 196 Vitest tests and the web build pass.
- **Change `business-types` (2026-11-11): 6/7 tasks (open: 4.2, the owner makes one real call to the demo business).**
  - **The type:** `BusinessProfile.BusinessType` (`HomeServices` default, or `Restaurant`), fixed after creation.
  - **Packs:** `IBusinessTypePack.BuildAsync` returns the call's prompt, tools and (restaurants) menu version.
    `HomeServicesPack` holds today's logic. `RestaurantPack` builds from the live menu, or, with no published menu or
    orders switched off, the "no orders" assistant with only `transfer_to_person` (phone-ordering 4.1).
    `AssistantService` routes by type, and `VapiAssistantBuilder` sends only the call's tools.
  - **Tool check:** the dispatcher refuses a tool that another type offers.
  - **Restaurants:** no trades, and no Services section in Settings. Admin create takes a type, and the type is in
    `/api/me`, `/api/session` and the admin list.
  - **Gate:** 1337 .NET tests and 199 Vitest tests pass.
  - **Rotate `Vapi:WebhookSecret`:** it was shown in session output on 2026-11-11; see the change's record.
- **Change `restaurant-menu` (2026-11-11): 7/8 tasks (open: 4.2, the owner reviews a real or sample menu).**
  - **Model:** `Domain/Menus` (`Menu`, `MenuValidator`, ids such as `it_` plus 10 base32 characters).
  - **Store:** `DynamoMenuStore`: gzip JSON (300 KB limit); a draft, versions `MENU#V#`, the live pointer; publish
    is one transaction and a draft publishes once; 20 versions kept; sold-out marks per local day.
  - **Service and import:** `MenuService` and `MenuCsvImporter` (problems by line).
  - **API:** `/api/menu`, and the same under `/api/admin/businesses/{id}/menu`.
  - **Page:** `/menu` (`web/src/menu/MenuPanel.tsx`), shared with the admin tab.
  - **Docs:** `docs/restaurant-menu.md`.
  - **Not yet:** the assistant does not read the menu yet; that is `phone-ordering`.
- **Change `phone-ordering` (2026-11-12): 10/11 tasks (open: 6.2, the owner makes two real order calls).**
  - **Ordering:** `OrderingService` (`Application/Ordering`): an order session per call (`ORDERSESSION#`), matched by
    `MenuMatcher`, priced in cents by `OrderPricing`; `place_order` needs the read-back (`ReviewedHash`) and the
    caller's yes. One order per call: a claimed session is always finished with the same order id, saved once.
  - **Orders:** `ORDER#` items, daily numbers (`ORDERSEQ#`, C-101), GSI1 `T#{t}#ORDERS`; outcome `OrderPlaced`.
  - **Tools:** `search_menu`, `add_item`, `change_item`, `remove_item`, `review_order`, `place_order` (`OrderTools.cs`).
  - **Alerts:** `OrderPlaced` email (allergy lines first) and `OrderConfirmation` text, through `CallNotifier`.
  - **Assistant:** `restaurant-assistant.v1.md` and `restaurant-no-orders.v1.md` (`RestaurantPromptBuilder`, menu
    capped at 12,000 characters).
  - **Dashboard:** "Phone orders" settings card, "Order placed" pill and filter, the call page's Order card.
  - **Docs:** `docs/phone-ordering.md`.
  - **Gate 2026-11-12:** 1511 .NET tests (0 warnings), lint, 231 Vitest tests, the web build with its secret scan,
    and `openspec validate phone-ordering` pass. Prompt: 6,105 characters for the example menu; a 150-item menu lists
    at 10,114 (descriptions dropped), about 15,200 in all.
- **How calls work:** all four D9 tools are live (`src/DispatchAi.Api/Webhooks/Tools/`), run by `VapiToolDispatcher`
  (one result per call, result XOR error, HTTP 200, 4 s budget, then the tool's `Fallback`); `ChangesState` tools run
  once per `toolCallId` (`IToolResultStore`). Routing (tenant, conversation) has the same budget; if storage is down,
  every call still gets HTTP 200 (`WithoutStorage`: the safety screen, else the fallback) and an assistant request is
  declined politely within `Vapi:AssistantBudgetMilliseconds`. Free-text answers must be grounded in the caller's
  words (`AnswerGrounding`). The assistant is built from `workflows/prompts/assistant.v1.md`; its tools call
  `{Vapi:PublicBaseUrl}/webhooks/vapi`, so start the tunnel first and pass its address to the API
  (docs/local-development.md section 7). Raw captures in `captures/` contain caller data and the webhook secret:
  never commit them.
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
