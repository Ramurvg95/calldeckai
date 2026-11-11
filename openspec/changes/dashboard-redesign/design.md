# Design: Dashboard redesign and overview

## Context

See proposal.md (Why). The dashboard is React 19, Vite, Tailwind CSS 4 and React Router, with no UI library. Its
pages:
- sign-in;
- the call list, at `/`;
- the call detail, at `/conversations/{id}`. Alert emails link there, so the address stays;
- the calendar.

Tests are Vitest with Testing Library and msw, and select by role and label.

The API reads calls from the tenant's call index: `GSI1PK = T#{tenant}#CONV`, sort key `{startedAtUtc}#{id}`,
newest first. So a time range is one query.

## Goals / Non-Goals

**Goals:**
- the first screen answers "what happened, and what do I need to do";
- every page looks like one product, on a phone too;
- no new runtime dependency, no third-party asset;
- everything shown today stays.

**Non-Goals:** follow-up workflow (marking done, notes), settings page, dark mode, analytics beyond 7 days.

## Decisions

### V1. Visual system: Tailwind theme tokens, a small component set

`web/src/index.css` defines the theme with Tailwind 4's `@theme`:

| Token | Value | Use |
|---|---|---|
| brand | indigo 600 (`#4f46e5`), hover indigo 700 | primary buttons, active navigation, links |
| ink | slate 900 / 600 / 500 | headings / body / secondary text |
| surface | white cards on slate 50, borders slate 200 | page and cards |
| safety | red 700 text on red 50, border red 200 | safety escalation |
| urgent | amber 800 text on amber 50 | urgent |
| success | emerald 700 text on emerald 50 | booked, sent |
| neutral | slate 700 text on slate 100 | other outcomes |

- **Type:** the system font stack (`ui-sans-serif, system-ui, …`): no web font, so nothing loads from Google and text
  renders immediately. Sizes come from Tailwind's scale. Page titles are `text-2xl font-semibold`, and the headline
  numbers `text-3xl font-semibold tabular-nums`.
- **Shape:** cards are rounded (`rounded-xl`), with a hairline border and a very light shadow. Spacing follows a
  4-pixel scale.
- **Contrast:** every text/background pair above is a Tailwind pair with at least 4.5:1 contrast (checked with each
  pill's colours in task 1.1).

Components in `web/src/components/`: `AppShell`, `Card`, `StatusPill` (replaces `SafetyBadge` and is used for
outcome, urgency and safety), `Button`, `EmptyState`, `Skeleton`, `Stat` (a headline number with its label), and
`Icon` (about 12 inline SVG paths: phone, calendar, alert, check, search, filter, chevron, menu, clock, user,
message, transfer).

*Alternatives:* a component library (shadcn/ui, MUI) or an icon package. Rejected for this change: new dependencies,
a bigger bundle, and our needs are small. A web font (Inter) was also rejected: it would be self-hosted or loaded
from Google, and the system fonts look professional on every device.

### V2. App shell and routes

| Path | Page |
|---|---|
| `/` | Overview (new) |
| `/calls` | Call list with search and filters (moved from `/`) |
| `/conversations/:id` | Call detail (unchanged address) |
| `/calendar` | Calendar |

- **Wide screens (≥ 1024 px):** a fixed left sidebar (240 px) holds the logo, the three links (`aria-current="page"`
  on the current one), and the business name with sign-out at the bottom.
- **Narrow screens:** a top bar with the logo and a menu button (`aria-expanded`, `aria-controls`) that opens the
  same links as a panel; Escape closes it.
- The "no notification address" warning stays above the page content.

### V3. Overview API

`GET /api/overview`, tenant from the membership as for every dashboard endpoint:

```json
{
  "timeZone": "America/Chicago",
  "today": { "calls": 3, "booked": 1, "callbacks": 1, "safety": 0, "abandoned": 1, "afterHours": 2, "averageReplyMs": 2140 },
  "week":  { "calls": 7, "booked": 3, "callbacks": 2, "safety": 1, "abandoned": 1, "afterHours": 2, "averageReplyMs": 2290 },
  "perDay": [ { "date": "2026-11-04", "calls": 0 }, …, { "date": "2026-11-10", "calls": 3 } ],
  "followUp": [ { "id": "…", "startedAtUtc": "…", "reason": "callback_requested", "callerName": "Ram", "callerNumber": "***6295", "problem": "Active water leak" } ],
  "recent": [ …the 5 newest call list items… ],
  "businessNumber": "+14016846065"
}
```

`ConversationQueries.OverviewAsync` queries the call index for the local week. The start is midnight six days ago in
the business's time zone, converted to UTC, and the query is `GSI1SK >= {start}`, capped at 2,000 items. It then
computes everything in memory:

- **After-hours:** the start time is outside the profile's opening hours. This reuses the hours check of
  `live-transfer`'s rules.
- **Average reply:** the mean of the calls' `latency.turnAverageMs`, over calls that have one.
- **Follow-up reasons, in this order:**
  1. `safety_escalated`;
  2. `transfer_not_answered` (transfer status not answered or failed);
  3. `alert_not_sent` (a business alert failed or was skipped for no address);
  4. `callback_requested` (outcome lead captured).

  A call is listed once, with its first reason. Listing alert problems reads the call's notification records only
  for calls that have a safety, urgent or transfer kind (at most a few per week).
- **`businessNumber`:** the tenant's Vapi number, for the empty state. *Found during implementation (task 4.1):*
  phone numbers are platform mappings only, so the tenant's data does not hold them. The field is `null` for now, and
  the empty state uses a generic message, as the spec's "if known" allows.

### V4. Search and filters

`GET /api/conversations?q=&outcome=&urgency=&safety=true&from=&to=&cursor=&limit=`:

- Without `q` or filters, the behaviour and cursor are as today.
- With them, `ConversationQueries` reads index pages newest first, filters in memory and fills the page. It stops at
  `Dashboard:SearchScanLimit` (default 1,000) calls per request and returns `nextCursor` (to continue) and
  `scanLimitReached` (so the page can say older calls were not searched). `from` and `to` become a key range on the
  index, so a date filter reads only those days.
- **Matching:**
  - `q` matches case-insensitively in the caller name, the category label and the trade.
  - If `q` contains digits, its digits must appear in the caller number's digits. Matching is done on the server
    with the full number; the result still shows the masked number.
- **Caller name:** `Conversation.CallerName` is set when `book_appointment` or `capture_lead` links an appointment
  or lead. For calls made before this change, the name comes from the linked lead or appointment when one is listed;
  no migration is run.
- **Validation:** an unknown `outcome` or `urgency`, a bad date, or `from` after `to` gives 400 naming the parameter.

*Alternative:* a search index (OpenSearch) or DynamoDB filter expressions. Rejected. A search index is a fixed
monthly cost. A filter expression still reads and pays for every item, and cannot search inside the JSON document
we store. At pilot volume, in-memory filtering over a capped scan is simpler and well within cost.

### V5. Call detail layout

- **Header:** "Call from ***6295" (or the caller's name), the local date and time, and pills for outcome, urgency and
  safety. The safety notice stays directly under the header.
- **Two columns on wide screens, one on phones:**
  - **Main:** the intake summary (customer-reported), then the transcript as a conversation. Caller turns are left
    in light grey bubbles and assistant turns right in brand-tinted bubbles, each with its offset.
  - **Side:** cards for the caller (name, number), "Appointment booked" or "Callback requested", "Email alerts",
    "Texts to the caller", "Asked for a person" and "Call timing".

Section names and roles stay the same (`region` with the same labels), so the current tests keep their meaning.

### V6. Calls per day chart

Seven vertical bars in plain HTML and CSS: one brand colour, the count above each bar and the weekday below. The
values are also in a visually hidden table, so screen readers get the numbers. A chart library is not justified for
one bar chart.

## Risks / Trade-offs

- **[A redesign breaks the tests' selectors]** → Tests select by role and accessible name; those stay. Tests whose
  page moved (`/` → `/calls`) are updated on purpose, task by task.
- **[In-memory search does not scale]** → Fine at pilot volume, capped, and it says when the cap is reached. A search
  index is a later decision with measured volume.
- **["Looks impressive" is subjective]** → The owner reviews each milestone in the browser (task 6.2) before the
  change is finished.
- **[After-hours uses opening hours, not "the business was busy"]** → That is how the receptionist's value is usually
  shown (calls the business would have missed). The label says "after hours".

## Migration Plan

Front-end only, plus additive API fields and parameters. `/` now shows the overview, and the list is at `/calls`.
Links in alert emails go to `/conversations/{id}` and keep working.
