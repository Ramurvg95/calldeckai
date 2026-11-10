# Proposal: Dashboard redesign and overview

## Why

The dashboard works but looks like a prototype: plain lists, little hierarchy, and no answer to an owner's first
question, "what happened today, and what do I need to do?". AI receptionist products for trades businesses lead with
exactly that: calls handled, bookings, callbacks to return and urgent calls, at a glance. The owner wants the
dashboard to be "impressive and competent" next to them (2026-11-10). The owner chose:

- a redesign of every page plus an overview home page, with search and filters on the call list;
- a clean, professional style: light, calm, one brand colour, clear status colours.

## What Changes

- **A design system** (Tailwind theme tokens and a few shared components) used by every page:
  - one brand colour, status colours (safety red, urgent amber, booked green, neutral grey) and type scale;
  - cards, status pills, buttons, empty states, loading skeletons and an inline icon set.
- **A new app shell:** a left sidebar with Overview, Calls and Calendar on wide screens, and a compact top bar with a
  menu on phones. The business name and the signed-in user appear with sign-out, and the "no notification address"
  warning stays visible.
- **An overview page** (the new home, `/`), for today and the last 7 days in the business's time zone:
  - headline numbers: calls, booked, callback requests, safety escalations, after-hours calls and average reply
    time;
  - calls per day for 7 days;
  - a **needs follow-up** list: safety escalations, callback requests, transfers not answered and alert emails not
    sent;
  - the latest calls.
  - All of it comes from one new endpoint, `GET /api/overview`.
- **The call list** moves to `/calls` and gains:
  - search by caller name, phone digits or problem;
  - filters by outcome, urgency, safety and date range, kept in the address so a filtered view can be bookmarked;
  - clearer rows with status pills.
  - The list endpoint gains matching query parameters. The caller's name is stored on the call when a booking or
    callback request is made, so search can find it.
- **The call detail** is laid out as a header, then a two-column page:
  - the header shows the outcome, urgency, safety and time;
  - one column has the summary and the transcript as a conversation;
  - the other has cards for the caller, the appointment or callback, the alerts and texts, the transfer and the call
    timing. Everything on it today stays.
- **Sign-in and Calendar** are restyled to match.
- Everything works on a phone (most owners will check from one) and stays accessible: keyboard, labels, contrast.

## Capabilities

### New Capabilities

- `business-overview`: the overview's figures, follow-up list and latest calls, and how they are computed.
- `call-search`: searching and filtering the business's calls.
- `dashboard-design-system`: the shared look, layout and accessibility rules every dashboard page follows.

### Modified Capabilities

None in `openspec/specs/` yet. The dashboard's current pages are specified in the unarchived `mvp-first-call-journey`
(`dashboard-web`); everything they show today stays, and the additions are written into the new capabilities.
**Archive after `mvp-first-call-journey`.**

## Out of scope

- **Marking a callback or follow-up as done**, notes and assigning work (the owner chose the version without it).
- **A business settings page**, with alert emails and transfer number (still in the seed file).
- **Dark mode.**
- **Charts beyond calls per day**, and exports.
- **New UI dependencies:** no component library, chart library, icon package or web font. Tailwind and inline SVG
  only, so the bundle stays small and nothing loads from third-party servers.
- **Any change to what callers hear**, and any AWS change.

## Impact

- **Web (`web/`):** every page, a new `components/` set, the router (`/` becomes Overview, the list moves to
  `/calls` and `/` links are updated), and the Vitest tests for each page.
- **API:**
  - new `GET /api/overview`;
  - `GET /api/conversations` gains `q`, `outcome`, `urgency`, `safety`, `from` and `to`;
  - the conversation record gains the caller's name.
  - `docs/api.md` is updated.
- **Performance:** at pilot volume (about 1,500 calls a month), the overview reads one time range of the tenant's call
  index, at most a few hundred items. Search reads newest-first pages up to a cap (design).
- **Cost:** none in Stage 1. In Stage 2, a few more DynamoDB reads per dashboard visit (fractions of a cent).
