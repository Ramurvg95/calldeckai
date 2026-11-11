# Tasks

Builds on `business-types`; **archive after it**. Each milestone leaves `dotnet build` (0 warnings), `dotnet test`,
`npm run lint`, `npm test` and `npm run build` green. No new dependency. Each behaviour's test is shown to fail with the
code broken on purpose, then the code restored.

## 1. M1: The menu model and storage

- [x] 1.1 Add the model, ids, limits and `MenuValidator` (M1). Verify: unit tests for "Item with a required size",
  "Invalid choice group", each limit, negative totals, repeated names, and error paths.
- [x] 1.2 Add the menu store: draft (versioned), published versions with the live pointer (publish transaction),
  keep 20, restore, and sold-out by local date (M2). Verify: DynamoDB Local tests for a stale draft save, concurrent
  publishes (one wins), the live pointer, pruning, "Next day" with a fixed clock across the time zone's midnight, and
  the size limit. Record the measured compressed size of a generated 500-item menu.

## 2. M2: API and import

- [x] 2.1 Add the menu service and `/api/menu` (M3), with roles, the admin endpoints, audit lines and 404 for other
  types. Verify: API tests for "Unpublished change", "Publish", "Staff cannot edit the draft", "Kitchen marks an item
  sold out" (staff allowed, logged), "Another restaurant's menu", the home-services 404, and the admin audit line.
- [x] 2.2 Add the CSV importer (M4) and `POST /api/menu/import`. Verify: unit tests for the choices format, quoting,
  "Import with an error", add versus replace; API tests for "Import accepted" and an import refused with errors.
  `docs/api.md` and a new `docs/restaurant-menu.md` (the CSV format with an example file) written.

## 3. M3: The Menu page

- [x] 3.1 Add `/menu` for restaurants: categories, items, the item editor with choice groups and availability hours,
  draft save and discard, and the unpublished changes count (M5). Verify: Vitest tests for adding an item with a
  required size, field errors mapped to the right item, a 409 conflict, and the leave warning.
- [x] 3.2 Add publish with the changes list, versions and restore, sold-out switches (staff too), the import dialog,
  the callers' summary, and the admin area tab. Verify: Vitest tests for each; staff see only the live menu and the
  switches; the accessibility test covers `/menu`.

## 4. M4: Verification

- [x] 4.1 Run the full quality gate and the real flow locally: create a restaurant, import a sample menu CSV, fix an
  error, publish, mark an item sold out as staff, and restore a version. Verify: all pass, and the results are
  recorded.
- [ ] 4.2 **Owner:** enter or import the pilot restaurant's real menu (or a realistic sample) and review it on the Menu
  page. Verify: the owner's feedback is recorded.

## Verification record

- 2026-11-11, quality gate:
  - `dotnet build`: 0 warnings.
  - `dotnet test`: 1398/1398.
  - `npm run lint`: clean.
  - `npm test`: 214/214, 18 files.
  - `npm run build`: built, and the scan passed (the example CSV is served as `/menu-example.csv`).
- Break proofs, each run then restored:
  - the model: 5;
  - the store: 5;
  - the API: 6;
  - the import: 5 (one redone because it did not compile);
  - the page: 7.

  Every break failed at least one test.
- Real flow, on DynamoDB Local through the running API:
  - An admin created `flow-tandoor` as a restaurant. An owner and a staff member joined by invitation.
  - The owner's import with "twelve" as a price gave "line 2: Price 'twelve' is not an amount such as 12.50."
  - Fixed, it was accepted (3 items) and published as version 1. Staff publishing got 403.
  - Staff marked an item sold out, which was logged with the staff member's id.
  - The owner changed a price (14.00 → 15.00) and published version 2.
  - A restore based on an out-of-date draft version was refused with 409.
  - Restored from the current version, version 1 went to the draft (14.00), and was published as version 3. The kept
    versions were `[3, 2, 1]`, and the sold-out mark stayed.
  - A home-services business got 404 on `/api/menu`.
- Found on the way:
  - **Publishing twice.** The same draft could be published twice; a draft now publishes once.
  - **Unquoted commas in Choices** silently dropped options. Such rows are now refused.
  - **"Large +lots"** was read as an option's name. It is now reported as a bad price change.
  - **Size.** A 500-item menu is 264 KB compressed, not "far below" the 300 KB limit (design M2 note).
  - **The admin endpoint test** did not fill number-only route segments.

