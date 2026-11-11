# Proposal: Restaurant menu

## Why

A restaurant's assistant can only take orders from a menu it knows exactly: what is on it, what it costs, which choices
an item needs ("which size?") and what is sold out tonight. The platform owner sets restaurants up (tenant-onboarding),
so the menu must be easy to enter. The restaurant must be able to change it any day, and a change must never surprise
a call in progress. This is the second step of the restaurant plan (owner, 2026-11-11), after `business-types`.

## What Changes

- **A menu per restaurant:**
  - categories, each with items;
  - for each item: a name, a description, a price, dietary tags as the restaurant states them, and whether it is
    available;
  - **choice groups** per item, for example "Size: pick 1 (required)" or "Toppings: up to 5", with options that can
    change the price.
- **Draft and publish.** Restaurants and admins edit a draft. Publishing validates it and makes it the live menu as a
  new version. Calls use the version that was live when they started (from `phone-ordering`), so a price never
  changes mid-call. The last versions are kept, and an older one can be restored to the draft.
- **Sold out today.** A one-click toggle per item, by any member: staff in the kitchen too. It takes effect at once
  without publishing, and clears itself at the start of the next business day.
- **Import from a spreadsheet.** Paste or upload CSV (one row per item, choices in one column with a short written
  format) into the draft, with every problem listed by row. Nothing is stored unless the import is accepted.
- **A Menu page** in the dashboard for restaurants: edit categories, items and choices; see what changed since the
  last publish; publish; mark items sold out. The admin area gets the same page for any restaurant.
- **The menu a caller's assistant would see:** a read-only summary on the Menu page ("Callers can order 42 items in 6
  categories"), so the owner can check it before ordering goes live.

## Capabilities

### New Capabilities

- `restaurant-menu`: a restaurant's menu, its draft, published versions and sold-out items, and importing it.

### Modified Capabilities

None in `openspec/specs/` yet. It extends the restaurant type added by the unarchived `business-types`. **Archive
after `business-types`.**

## Out of scope

- **Taking orders, tax, totals and confirmation numbers** (`phone-ordering`). Prices are stored here, not added up.
- **Reading a menu from a PDF or photo with AI**: a later change, which will fill this draft for a person to check.
- **Importing from a till system** (Square, Toast, Clover); later, through an adapter.
- **Combos and meal deals**, item photos, and several menus by time of day (lunch/dinner). An item can be marked
  available only in some hours instead.
- **Any AWS change.**

## Impact

- **Code:**
  - the menu model and its validation (Domain);
  - a menu store (draft, versions, live pointer, sold-out);
  - a menu service;
  - the menu API under `/api/menu` and `/api/admin/businesses/{id}/menu`;
  - the CSV importer;
  - the Menu page and its components;
  - the restaurant navigation.
- **Tests:**
  - model validation;
  - store tests (versions, the size limit, sold-out reset by local day);
  - API tests (roles, tenant isolation, publish, import errors);
  - Vitest tests per page area;
  - accessibility;
  - break proofs.
- **Cost:** none.
