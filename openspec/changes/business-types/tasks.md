# Tasks

Builds on `tenant-onboarding`; **archive after it**. Each milestone leaves `dotnet build` (0 warnings), `dotnet test`,
`npm run lint`, `npm test` and `npm run build` green. Existing tests are not edited, except to add the type to an
expected response; that is the proof home services did not change. Each behaviour's test is shown to fail with the
code broken on purpose, then the code restored.

## 1. M1: The type

- [x] 1.1 Add `BusinessType` to the profile (B1) and type-based validation (B2), with the type fixed after creation.
  Verify: unit tests for an old profile reading as home services, "Restaurant created" (no trades),
  "Restaurant with a trade", and "Type cannot be changed".

## 2. M2: Packs

- [x] 2.1 Add `IBusinessTypePack`, `HomeServicesPack` (today's logic, moved) and `RestaurantPack` (not ready) (B3).
  The assistant builder sends only the pack's tools. Verify: the whole existing suite passes unchanged ("Home
  services unchanged"); a test that a restaurant's assistant request gets the "not set up yet" answer; startup fails
  for a type without a pack.
- [x] 2.2 Check tool calls against the pack (B4). Verify: "A tool outside the type" (not run, error result, log line
  with the name only); home-services tools still run.

## 3. M3: API and dashboard

- [x] 3.1 Add the type to `/api/me`, `/api/session`, the settings view and the admin list and create (B5). Verify: API
  tests for creating a restaurant, the type in each response, and trades required only for home services;
  `docs/api.md` updated.
- [x] 3.2 Dashboard: the type choice in admin create, and Settings without Services for restaurants. Verify: Vitest
  tests for "Restaurant settings" and the create form; the accessibility test still passes.

## 4. M4: Verification

- [x] 4.1 Run the full quality gate and the real commands (create a restaurant in the admin area, open its settings,
  call the API as the assistant request does). Verify: all pass, and the results are recorded.
- [ ] 4.2 **Owner:** one real call to the demo business; it behaves as before. Verify: the result is recorded.

## Verification record

- 2026-11-11, quality gate:
  - `dotnet build`: 0 warnings, 0 errors.
  - `dotnet test`: 1337/1337.
  - `npm run lint`: clean.
  - `npm test`: 199/199.
  - `npm run build`: built, and the scan passed.
  - `openspec validate business-types --strict`: valid.
- Existing tests were not edited, except to add the type to expected responses:
  - the `/api/me` record;
  - the session's JSON;
  - the "business created" audit line;
  - the admin list's cells;
  - the web fixtures.

  Test hosts gained a `Services` property, and the registry gained home-services overloads of its old signatures.
- Break proofs, each run then restored:
  - the type: 4;
  - the packs: 5;
  - the tool check: 3;
  - the API: 3;
  - the dashboard: 3.

  Every break failed at least one test. Two first attempts did not compile and were redone. One break proven only
  by removing both safeguards.
- Real commands, on a separate DynamoDB Local table:
  - `init-table`, `seed` and `grant-admin`.
  - Admin create of `luigis-pizza` as a restaurant: 201, type `restaurant`.
  - The same with a trade: 400, "Restaurants have no trades".
  - Its settings: `restaurant`, no trades.
  - Phone number assigned.
  - A real `assistant-request` webhook for the restaurant's number: declined with the "not available" message, and
    logged as "business type cannot take calls yet".
  - The demo business's number: the same five tools plus `endCall`, and its usual greeting.
- Found on the way:
  - **Pack tools.** The dispatcher's own tests run test-only tools, so the rule became "a tool some type offers runs
    only for those types". A test checks that every production tool belongs to a pack (design B4 note).
  - **Startup check.** Building the packs at startup reached storage and broke the Lambda hosting tests. Startup now
    checks the registrations instead.
  - **Incident, 2026-11-11.** During the real run, a request without a table name made ASP.NET's Development error
    page echo the request headers, and the value of `Vapi:WebhookSecret` was printed in the session output. It was
    never committed (checked: 0 repository files contain it). The scratch copies were deleted. **The owner rotates
    the secret.** Follow-up: the Development error page shows request headers, including `X-Vapi-Secret`, while the
    request log redacts them.
- **Follow-up, after the commit (2026-11-11):**
  - **The tool type check slowed the safety screen when storage hung**, because it read the profile first. It now
    reads the type the assistant request records on the conversation (design B4 note).
  - **Tests:** "A tool outside the type" now sends the assistant request first, as a real call does. A new test,
    "A call from before types runs its tools as before", covers old calls. Two break proofs (type not recorded, type
    ignored) failed the refusal test.
  - **Suite flakiness:** the full suite had been failing different 1–2 s timing tests in each run. The older commits
    `3530415` and `98a51bc` failed them too, so the code was not the cause. With at most 6 parallel test classes
    (`tests/DispatchAi.IntegrationTests/xunit.runner.json`), three full runs passed 1367/1367.

