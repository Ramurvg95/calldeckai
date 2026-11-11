# Tasks

Builds on `mvp-first-call-journey` and the changes after it; **archive after `mvp-first-call-journey`**. Each
milestone leaves `dotnet build` (0 warnings), `dotnet test`, `npm run lint`, `npm test` and `npm run build` green.
No new dependency. Each behaviour's test is shown to fail with the code broken on purpose, then the code restored.

## 1. M1: Versioned profile store

- [ ] 1.1 Add `Version`, `UpdatedAtUtc` and `UpdatedBy` to the profile item, with `GetSavedAsync` and the conditional
  `ReplaceAsync` (design S1). Seeding keeps overwriting and increases the version. Verify: DynamoDB Local store tests
  for: a first save of an unversioned item; a stale version refused with nothing written; two concurrent saves of
  the same version with exactly one success; seeding increasing the version.

## 2. M2: Settings API

- [ ] 2.1 Add `AssistantPromptBuilder.SpokenGreeting` and use it in `Build`. Verify: prompt tests showing that the
  greeting with and without a disclosure is unchanged, and that `SpokenGreeting` equals the greeting in the built
  prompt.
- [ ] 2.2 Add `BusinessSettingsService` (design S3) and `GET`/`PUT /api/settings` (design S2). Verify: API tests for
  the spec scenarios "Settings shown", "Greeting preview includes the AI disclosure", "Another tenant's settings are
  never returned", "Valid change saved", "Invalid change refused by field", "Someone else saved first" and "Log line"
  (the log names the fields and contains neither the addresses nor the number); 404 for a tenant with no profile;
  `updatedBy` never containing another member's id; `docs/api.md` updated.

## 3. M3: Settings page

- [ ] 3.1 Add the `/settings` route, the sidebar link and the gear icon, with the page shell: loading, the error with
  retry, the header with last saved, and the save bar with Discard and Save (design S4). Verify: Vitest tests for
  "Discard", the save bar appearing only after a change, and "Saved" after a successful save.
- [ ] 3.2 Build the Business, Service area, Services, What the assistant may say, Alerts and Transfers sections, with
  counters and the live greeting preview. Verify: Vitest tests that each field is saved in the request body; the
  preview adding the disclosure; the limits shown; adding and removing an alert address.
- [ ] 3.3 Build the hours editor (design S5) for opening hours and custom transfer hours. Verify: Vitest tests for
  closing a day, adding a second interval, copying Monday to weekdays, the local "closes after opens" message, and a
  server `hours[i]` error shown on the right day.
- [ ] 3.4 Show errors and conflicts: field errors, the error summary and focus, the 409 alert with "Load their
  version", and the warning when leaving with unsaved changes. Verify: Vitest tests for "Error shown at its field",
  "Conflict shown" and the leave confirmation; the accessibility test covers `/settings`.

## 4. M4: Documentation and verification

- [ ] 4.1 Update `docs/local-development.md` (the settings page, and that re-seeding overwrites dashboard edits) and
  `docs/api.md`, and run the full quality gate. Verify: all pass, and the results are recorded.
- [ ] 4.2 **Owner:** change the greeting and the hours in the browser, then make one real call and hear the new
  greeting. Verify: the owner's result is recorded.
