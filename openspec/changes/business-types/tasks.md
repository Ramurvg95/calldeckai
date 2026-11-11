# Tasks

Builds on `tenant-onboarding`; **archive after it**. Each milestone leaves `dotnet build` (0 warnings), `dotnet test`,
`npm run lint`, `npm test` and `npm run build` green. Existing tests are not edited, except to add the type to an
expected response; that is the proof home services did not change. Each behaviour's test is shown to fail with the
code broken on purpose, then the code restored.

## 1. M1: The type

- [ ] 1.1 Add `BusinessType` to the profile (B1) and type-based validation (B2), with the type fixed after creation.
  Verify: unit tests for an old profile reading as home services, "Restaurant created" (no trades),
  "Restaurant with a trade", and "Type cannot be changed".

## 2. M2: Packs

- [ ] 2.1 Add `IBusinessTypePack`, `HomeServicesPack` (today's logic, moved) and `RestaurantPack` (not ready) (B3).
  The assistant builder sends only the pack's tools. Verify: the whole existing suite passes unchanged ("Home
  services unchanged"); a test that a restaurant's assistant request gets the "not set up yet" answer; startup fails
  for a type without a pack.
- [ ] 2.2 Check tool calls against the pack (B4). Verify: "A tool outside the type" (not run, error result, log line
  with the name only); home-services tools still run.

## 3. M3: API and dashboard

- [ ] 3.1 Add the type to `/api/me`, `/api/session`, the settings view and the admin list and create (B5). Verify: API
  tests for creating a restaurant, the type in each response, and trades required only for home services;
  `docs/api.md` updated.
- [ ] 3.2 Dashboard: the type choice in admin create, and Settings without Services for restaurants. Verify: Vitest
  tests for "Restaurant settings" and the create form; the accessibility test still passes.

## 4. M4: Verification

- [ ] 4.1 Run the full quality gate and the real commands (create a restaurant in the admin area, open its settings,
  call the API as the assistant request does). Verify: all pass, and the results are recorded.
- [ ] 4.2 **Owner:** one real call to the demo business; it behaves as before. Verify: the result is recorded.
