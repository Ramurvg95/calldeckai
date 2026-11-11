# Proposal: Business types

## Why

The owner wants to offer the receptionist to restaurants: take phone orders from the restaurant's menu, confirm the
total, text a confirmation, and transfer to staff on request (2026-11-11). Restaurants are not a fourth trade. They
need different data (a menu), different tools (ordering instead of booking) and different dashboard pages.

Today "home services" is built into the core:
- the assistant is always built from trades;
- the call always gets the five home-services tools;
- a business must have at least one trade.

Copying the code for restaurants would double the work for every later business type (salons, clinics…). Instead,
this change makes the **business type** a plug-in point: the shared core stays one, and each type brings its own
script, tools and data. Home services becomes the first type, with no visible change.

The owner chose this order (2026-11-11). These are the decisions taken for the restaurant work (recommended defaults,
accepted with "go ahead"):
- pickup only, with delivery later;
- pay at pickup, with payment links later;
- one tax rate per restaurant;
- one business has one type;
- a real pilot restaurant to be found.

## What Changes

- **Every business has a type:** `home_services` (all existing businesses) or `restaurant`. It is chosen when the
  business is created and cannot be changed later; a business wanting another type is a new business.
- **Type packs.** Each type provides:
  - how the assistant is built for a call (its script and the facts it uses);
  - which tools the assistant gets;
  - which Settings sections apply.

  The home-services pack is today's behaviour, moved, unchanged.
- **Tools are checked against the type.** A tool the business's type does not offer is refused (the assistant of a
  restaurant can never call `book_appointment`).
- **Restaurants can be created**, but answer calls with "not set up yet" until ordering exists (change
  `phone-ordering`).
  - **Trades:** restaurants have none, and the trade rules apply only to home services.
  - **Settings:** they show the shared sections (business, hours, what the assistant may say, alerts, transfers),
    not Services.
- **The API and dashboard say the type:** `/api/me`, `/api/session`, the admin list and the admin create form, which
  gets a type choice.

## Capabilities

### New Capabilities

- `business-types`: a business's type, what each type decides, and how a tool outside the type is refused.

### Modified Capabilities

None in `openspec/specs/` yet. This changes behaviour from unarchived changes:
- `business-profile`: trades are required only for home services;
- `tenant-onboarding`: create takes a type;
- `business-settings`: sections depend on the type.

**Archive after `tenant-onboarding`.**

## Out of scope

- **The restaurant's menu** (change `restaurant-menu`), ordering (`phone-ordering`) and the kitchen's order screen
  (`kitchen-orders`).
- **Changing a business's type.**
- **Any other type** beyond the two.
- **Any AWS change.**

## Impact

- **Code:**
  - the profile (`BusinessType`, default home services when missing);
  - the validator;
  - a pack interface with the home-services pack (today's `AssistantService` and tool list);
  - the assistant builder;
  - the tool dispatcher;
  - API responses;
  - the admin create form;
  - the Settings page.
- **Tests:** every existing test keeps passing unchanged; that is the proof home services did not change. New tests
  cover restaurant creation and validation, the refused tool, the "not set up yet" answer, and the Settings sections.
- **Cost:** none.
