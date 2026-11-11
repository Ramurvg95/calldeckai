# Tasks

Builds on `mvp-first-call-journey` and the changes after it; **archive after `mvp-first-call-journey`**. Each
milestone leaves `dotnet build` (0 warnings), `dotnet test`, `npm run lint`, `npm test` and `npm run build` green.
No new runtime dependency.

## 1. M1: Design system and app shell

- [x] 1.1 Add the theme tokens (design V1) and the shared components (`Card`, `StatusPill`, `Button`, `EmptyState`,
  `Skeleton`, `Stat`, `Icon`); replace `SafetyBadge` with `StatusPill`. Verify: Vitest tests for each component's
  roles and text (spec "Status is shown the same way everywhere"); a test computing the contrast of each pill's text
  and background (at least 4.5:1).
- [x] 1.2 Build the app shell (design V2): sidebar on wide screens, menu on narrow ones, `aria-current`, Escape closes
  the menu, the notification warning kept. Verify: Vitest tests for "Current page marked", the menu opened and closed
  with the keyboard, and sign-out.
- [x] 1.3 Restyle sign-in in the new look. Verify: the existing sign-in tests pass unchanged.

## 2. M2: Search and filters

- [x] 2.1 Store the caller's name on the call when a booking or callback request is linked. Verify: webhook tests
  that `CallerName` is set by `book_appointment` and `capture_lead`, and updated by a second `capture_lead`.
- [x] 2.2 Add `q`, `outcome`, `urgency`, `safety`, `from` and `to` to the list API with the scan cap (design V4).
  Verify: API tests for "Search by name", "Search by number digits", "Urgent callbacks this week", "Invalid filter",
  "Older calls not searched" and tenant isolation; `docs/api.md` updated.
- [x] 2.3 Move the list to `/calls` with the search box, filters kept in the address and "Clear filters", and the new
  row design. Verify: Vitest tests for "Reload keeps filters", clearing, the empty result, and the scan-limit notice.

## 3. M3: Call detail

- [x] 3.1 Lay out the detail page as in design V5, keeping every section and its label. Verify: all existing detail
  tests pass; new tests that the transcript shows caller and assistant turns as distinct, labelled messages and that
  the header shows the status pills.

## 4. M4: Overview

- [x] 4.1 Add `GET /api/overview` (design V3). Verify: API tests for "Figures for a mixed week", "Average reply
  time", "A quiet day", "Callback request listed", "Booked call not listed", tenant isolation (spec "Another tenant's
  calls are never counted"), and the business's time zone at midnight.
- [x] 4.2 Build the overview page at `/`: headline figures for today and the week, the calls-per-day chart (design
  V6), the follow-up list, the latest calls and the empty state. Verify: Vitest tests for each spec scenario of
  `business-overview`, and that the chart's numbers are available to screen readers.

## 5. M5: Calendar and polish

- [x] 5.1 Restyle the calendar page. Verify: the existing calendar tests pass unchanged.
- [x] 5.2 Accessibility and phone pass: headings in order, focus rings, labels and 390 px width on every page.
  Verify: a Vitest test per page that every button and link has an accessible name and the headings are in order;
  the bundle check finds no external URLs (spec "No third-party assets").

## 6. M6: Documentation and verification

- [x] 6.1 Update `docs/api.md` and the dashboard section of `docs/local-development.md`, and run the full quality
  gate. Verify: all pass, and the results are recorded.
- [x] 6.2 **Owner:** review every page in the browser (desktop and phone width) with real test calls, together with
  call-flow-fixes task 4.2. Verify: the owner's feedback is recorded and agreed changes are made.

## Review record

- 2026-11-10, owner: reviewed the redesigned dashboard in the browser with the real test calls: "Looks good for now
  with UI and dashboard and will improvise this later." No changes requested; refinements are a later change.
