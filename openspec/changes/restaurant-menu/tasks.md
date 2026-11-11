# Tasks

Builds on `business-types`; **archive after it**. Each milestone leaves `dotnet build` (0 warnings), `dotnet test`,
`npm run lint`, `npm test` and `npm run build` green. No new dependency. Each behaviour's test is shown to fail with the
code broken on purpose, then the code restored.

## 1. M1: The menu model and storage

- [ ] 1.1 Add the model, ids, limits and `MenuValidator` (M1). Verify: unit tests for "Item with a required size",
  "Invalid choice group", each limit, negative totals, repeated names, and error paths.
- [ ] 1.2 Add the menu store: draft (versioned), published versions with the live pointer (publish transaction),
  keep 20, restore, and sold-out by local date (M2). Verify: DynamoDB Local tests for a stale draft save, concurrent
  publishes (one wins), the live pointer, pruning, "Next day" with a fixed clock across the time zone's midnight, and
  the size limit. Record the measured compressed size of a generated 500-item menu.

## 2. M2: API and import

- [ ] 2.1 Add the menu service and `/api/menu` (M3), with roles, the admin endpoints, audit lines and 404 for other
  types. Verify: API tests for "Unpublished change", "Publish", "Staff cannot edit the draft", "Kitchen marks an item
  sold out" (staff allowed, logged), "Another restaurant's menu", the home-services 404, and the admin audit line.
- [ ] 2.2 Add the CSV importer (M4) and `POST /api/menu/import`. Verify: unit tests for the choices format, quoting,
  "Import with an error", add versus replace; API tests for "Import accepted" and an import refused with errors.
  `docs/api.md` and a new `docs/restaurant-menu.md` (the CSV format with an example file) written.

## 3. M3: The Menu page

- [ ] 3.1 Add `/menu` for restaurants: categories, items, the item editor with choice groups and availability hours,
  draft save and discard, and the unpublished changes count (M5). Verify: Vitest tests for adding an item with a
  required size, field errors mapped to the right item, a 409 conflict, and the leave warning.
- [ ] 3.2 Add publish with the changes list, versions and restore, sold-out switches (staff too), the import dialog,
  the callers' summary, and the admin area tab. Verify: Vitest tests for each; staff see only the live menu and the
  switches; the accessibility test covers `/menu`.

## 4. M4: Verification

- [ ] 4.1 Run the full quality gate and the real flow locally: create a restaurant, import a sample menu CSV, fix an
  error, publish, mark an item sold out as staff, and restore a version. Verify: all pass, and the results are
  recorded.
- [ ] 4.2 **Owner:** enter or import the pilot restaurant's real menu (or a realistic sample) and review it on the Menu
  page. Verify: the owner's feedback is recorded.
