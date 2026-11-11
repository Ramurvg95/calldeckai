# Tasks

Builds on `mvp-first-call-journey` and the changes after it; **archive after `mvp-first-call-journey`**. Each
milestone leaves `dotnet build` (0 warnings), `dotnet test`, `npm run lint`, `npm test` and `npm run build` green.
No new dependency. Each behaviour's test is shown to fail with the code broken on purpose, then the code restored.

## 1. M1: Versioned profile store

- [x] 1.1 Add `Version`, `UpdatedAtUtc` and `UpdatedBy` to the profile item, with `GetSavedAsync` and the conditional
  `ReplaceAsync` (design S1). Seeding keeps overwriting and increases the version. Verify: DynamoDB Local store tests
  for: a first save of an unversioned item; a stale version refused with nothing written; two concurrent saves of
  the same version with exactly one success; seeding increasing the version.

## 2. M2: Settings API

- [x] 2.1 Add `AssistantPromptBuilder.SpokenGreeting` and use it in `Build`. Verify: prompt tests showing that the
  greeting with and without a disclosure is unchanged, and that `SpokenGreeting` equals the greeting in the built
  prompt.
- [x] 2.2 Add `BusinessSettingsService` (design S3) and `GET`/`PUT /api/settings` (design S2). Verify: API tests for
  the spec scenarios "Settings shown", "Greeting preview includes the AI disclosure", "Another tenant's settings are
  never returned", "Valid change saved", "Invalid change refused by field", "Someone else saved first" and "Log line"
  (the log names the fields and contains neither the addresses nor the number); 404 for a tenant with no profile;
  `updatedBy` never containing another member's id; `docs/api.md` updated.

## 3. M3: Settings page

- [x] 3.1 Add the `/settings` route, the sidebar link and the gear icon, with the page shell: loading, the error with
  retry, the header with last saved, and the save bar with Discard and Save (design S4). Verify: Vitest tests for
  "Discard", the save bar appearing only after a change, and "Saved" after a successful save.
- [x] 3.2 Build the Business, Service area, Services, What the assistant may say, Alerts and Transfers sections, with
  counters and the live greeting preview. Verify: Vitest tests that each field is saved in the request body; the
  preview adding the disclosure; the limits shown; adding and removing an alert address.
- [x] 3.3 Build the hours editor (design S5) for opening hours and custom transfer hours. Verify: Vitest tests for
  closing a day, adding a second interval, copying Monday to weekdays, the local "closes after opens" message, and a
  server `hours[i]` error shown on the right day.
- [x] 3.4 Show errors and conflicts: field errors, the error summary and focus, the 409 alert with "Load their
  version", and the warning when leaving with unsaved changes. Verify: Vitest tests for "Error shown at its field",
  "Conflict shown" and the leave confirmation; the accessibility test covers `/settings`.

## 4. M4: Documentation and verification

- [x] 4.1 Update `docs/local-development.md` (the settings page, and that re-seeding overwrites dashboard edits) and
  `docs/api.md`, and run the full quality gate. Verify: all pass, and the results are recorded.
- [ ] 4.2 **Owner:** change the greeting and the hours in the browser, then make one real call and hear the new
  greeting. Verify: the owner's result is recorded.

## Verification record

- 2026-11-10, quality gate:
  - `dotnet build`: 0 warnings, 0 errors.
  - `dotnet test`: 1248/1248.
  - `npm run lint`: clean.
  - `npm test`: 162/162, 13 files.
  - `npm run build`: built, and the secret and asset scan passed.
  - `openspec validate business-settings --strict`: valid.
- Break proofs, each run then restored:
  - store: 3 breaks;
  - greeting: 2 breaks;
  - settings service and API: 6 breaks;
  - page: 15 breaks.

  Every break failed at least one test.
- Real commands, on a separate DynamoDB Local table:
  - `seed` twice wrote versions 1 and 2.
  - The running API answered `GET /api/settings` with 200 and the spoken greeting with its disclosure.
  - `PUT` gave 200 (version 3 → 4, `updatedBy: self`).
  - The same version again gave 409.
  - A bad transfer number gave 400 naming `transferNumber`.
  - No token gave 401.
  - Log line: `Settings saved for tenant demo-main-street by demo-owner: version 4, changed greeting`.
- Found on the way:
  - **Inotify limit:** the new API test class first built a web host per test, and the suite hit WSL's limit of 128
    inotify instances (7 unrelated tests failed). It now shares one host per class.
  - **Stale build in a real run:** a real run with `--no-build` used a build left over from a break proof. Rebuilt
    and re-checked.

