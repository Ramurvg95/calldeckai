# Proposal: Business settings in the dashboard

## Why

Everything a business has configured lives in `seed/demo-tenant.json` and only changes when a developer runs `seed`:
- its name, greeting and time zone;
- its opening hours and service area;
- which trades it offers;
- what the assistant may say;
- where alert emails go;
- where calls are transferred.

A real customer has to change these themselves: new hours, a new alert address, a different transfer number. The owner
chose this as the next change (2026-11-10).

## What Changes

- **A Settings page** (`/settings`, in the sidebar) where a member of the business edits, in sections:
  - **Business:** name, the greeting callers hear, with a preview of exactly what the assistant says first, and the
    time zone.
  - **Opening hours:** per weekday, closed or one or more intervals (for example a lunch break).
  - **Service area:** a description and the postal codes served.
  - **Services:** which trades are offered (plumbing, HVAC, electrical).
  - **What the assistant may say:** approved tips, and extra instructions, with the length limits shown.
  - **Alerts:** up to five notification email addresses.
  - **Transfers:** the transfer number, and whether transfers follow the opening hours or their own hours.
- **One save for the page.**
  - The page saves all sections at once, with "Save changes" and "Discard".
  - Validation errors are shown next to their fields, using the same rules as today.
  - An unsaved change is pointed out before leaving the page.
- **No lost updates.**
  - Settings carry a version. A save based on an older version is refused, and the page shows the current settings.
  - The page also shows who saved last and when.
- **API:** `GET /api/settings` and `PUT /api/settings`. The log names the fields changed and who changed them, never
  the values.
- Changes take effect on the **next call**: the assistant is built per call. Bookings and transfers use the hours at
  once.

## Capabilities

### New Capabilities

- `business-settings`: viewing and changing a business's own settings from the dashboard, including validation,
  versioning and what changes take effect when.

### Modified Capabilities

None in `openspec/specs/` yet. The profile's fields and validation are specified in the unarchived
`mvp-first-call-journey` (`business-profile`) and the later changes; they are unchanged, and the editing behaviour is
written into `business-settings`. **Archive after `mvp-first-call-journey`.**

## Out of scope

- **Roles.** Every active member of the business can edit its settings. Owner/staff roles are a later change.
- **Per-category trade configuration** (enabled categories, extra booking questions such as the gate code). It stays
  in the seed file for now.
- **Verifying alert email addresses**, for example with a confirmation email.
- **Phone numbers** (which Vapi numbers belong to the business) and calendar settings (they have their own page).
- **A history of past settings** beyond "last saved by … at …".
- **Any AWS change.**

## Impact

- **Code:**
  - the profile store (a version and the last change, with a conditional write);
  - a settings endpoint pair, using the existing validator;
  - the assistant's greeting logic, exposed for the preview;
  - a new web page and its components;
  - the sidebar.
- **Seed:** `seed` still overwrites the profile (it is the developer's tool). The docs warn that re-seeding replaces
  settings edited in the dashboard.
- **Tests:** store tests (version conflicts), API tests (validation, conflicts, tenant isolation, log content), Vitest
  tests per section, and the accessibility test for the new page.
- **Cost:** none.
