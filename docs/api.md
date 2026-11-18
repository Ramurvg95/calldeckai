# API

The backend serves three kinds of traffic:

| Path | Who calls it | Authentication |
|---|---|---|
| `/api/*` | The business dashboard | JWT bearer token + tenant membership |
| `/webhooks/vapi` | Vapi, during calls | Shared secret header (ADR 0005) |
| `/health` | Load balancers, monitoring | None |

In **Development**, the full machine-readable description is served at `GET /openapi/v1.json` (OpenAPI 3). It is not
served in any other environment.

## Dashboard API

### Authentication and tenant

Every `/api/*` request needs `Authorization: Bearer <JWT>` (design D12). The token's `sub` claim is the user; the
business (tenant) the request acts for comes **only** from that user's active memberships:

| Situation | Result |
|---|---|
| No token, or an invalid, expired or wrongly addressed token | `401` |
| Valid token, but the user is not a member of any business | `403` |
| Member of exactly one business | That business |
| Member of several | Send `X-Tenant-Id: <tenant id>`; it must be one of theirs, otherwise `403` |

A tenant id anywhere else in the request (query string, body) is ignored. Locally, tokens come from
`dotnet user-jwts` (see [local-development.md](local-development.md)). In production they come from the login
service, still to be chosen (tenant-onboarding).

**Roles.** Each member is an `owner` or `staff` (business-team). Staff get `403` "Only an owner of this business can
do this." on:
- `PUT /api/settings`;
- `POST /api/calendar/connect`, `PUT /api/calendar` and `DELETE /api/calendar`.

Memberships made before roles existed are owners.

### `GET /api/session`

Needs a valid token but **no** membership, so it answers people who have not joined a business yet. It lists the
signed-in user's businesses, by name, with their role in each. An empty list means "not a member of a business yet".

```json
{ "userId": "demo-owner", "platformAdmin": false, "businesses": [ { "tenantId": "demo-main-street", "name": "Main Street Home Services", "role": "owner", "businessType": "home_services" } ] }
```

Errors are [RFC 9457 problem details](https://www.rfc-editor.org/rfc/rfc9457) (`application/problem+json`). Enum
values are lowercase snake_case strings, for example `"urgent"`, `"safety_escalated"`.

### `GET /api/me`

The signed-in user and the business the request acts for. `timeZone` (IANA) is the business's time zone: show
times in it. `businessName` and `timeZone` are `null` if the business has no profile yet. `notificationsConfigured`
is `false` while the business has no address for alert emails: show a warning.

```json
{ "userId": "demo-owner", "tenantId": "demo-main-street", "businessName": "Main Street Home Services", "timeZone": "America/Chicago", "notificationsConfigured": true, "role": "owner", "businessType": "home_services" }
```

### `GET /api/overview`

Today and the last 7 days, in the business's time zone (today included): the overview page.

```json
{
  "timeZone": "America/Chicago",
  "today": { "calls": 1, "booked": 1, "callbacks": 0, "safety": 0, "abandoned": 0, "afterHours": 0, "averageReplyMs": 2000 },
  "week":  { "calls": 7, "booked": 3, "callbacks": 2, "safety": 1, "abandoned": 1, "afterHours": 2, "averageReplyMs": 2500 },
  "perDay": [ { "date": "2026-11-04", "calls": 1 }, { "date": "2026-11-05", "calls": 1 }, … ],
  "followUp": [ { "id": "…", "startedAtUtc": "…", "reason": "callback_requested", "callerName": "Ram", "callerNumber": "***6295", "problem": "Active water leak" } ],
  "recent": [ …the 5 newest calls, as in the list… ],
  "businessNumber": null
}
```

- `booked` counts handled calls: booked appointments and, for a restaurant, placed orders (the page names it "Orders
  placed" for a restaurant).
- `afterHours`: calls that started outside the business's opening hours.
- `averageReplyMs`: the mean of the calls' average reply times, over calls with measured timing. It is `null` without
  any.
- `perDay`: always 7 entries, oldest first, including days without calls.
- `followUp`: at most 10, newest first, each call once with its first reason:
  1. `safety_escalated`;
  2. `transfer_not_answered`;
  3. `alert_not_sent` (an alert email failed, or there is no address; a placed order's kitchen email included);
  4. `callback_requested`.
- `businessNumber` is `null` until the tenant's own data holds its phone number (it is a platform mapping today).

### `GET /api/conversations`

The business's calls, newest first.

| Query parameter | Default | Meaning |
|---|---|---|
| `limit` | 25 | Page size, 1–100. Anything else is `400`. |
| `cursor` | none | The `nextCursor` of the previous page. Omit it for the first page. |
| `q` | none | Search: the caller's name, the problem or the trade (any part, any case). Its digits, if any, must appear in the caller's number: `6295` finds `+14023586295`. |
| `outcome` | none | One of the outcomes below. |
| `urgency` | none | `urgent`, `soon` or `routine`. |
| `safety` | `false` | `true`: only calls escalated for safety or flagged for review. |
| `from`, `to` | none | Local dates in the business's time zone, `yyyy-MM-dd`, both included. |

Invalid values give `400` with a `title` naming the parameter. With any search or filter, the API reads the business's
calls newest first and keeps the matches, reading at most `Dashboard:SearchScanLimit` calls (default 1,000) per
request. When it stops there, `scanLimitReached` is `true` and `nextCursor` continues the search with older calls.

```json
{
  "items": [
    {
      "id": "6f0c…",
      "startedAtUtc": "2026-11-30T15:00:00+00:00",
      "callerNumber": "***0123",
      "durationSeconds": 184,
      "trade": "plumbing",
      "urgency": "urgent",
      "outcome": "booked",
      "safetyFlags": [],
      "callerName": "Pat Tester",
      "problem": "Active water leak"
    }
  ],
  "nextCursor": "eyJHU0kx…",
  "scanLimitReached": false
}
```

- `callerNumber` is masked to its last 4 digits in the list; the full number is in the detail. `callerName` comes from
  the call's booking or callback request (`null` without one); `problem` is the intake category in words.
- `nextCursor` is `null` on the last page. Treat it as opaque: it is only valid for the same business's list, and a
  cursor from anywhere else is rejected with `400`.
- `outcome` is one of `safety_escalated`, `booked`, `order_placed`, `lead_captured`, `info_only`, `abandoned`, or `null` while the
  call's end-of-call report has not arrived. It is derived from what the backend recorded, never from a model summary.
- `safetyFlags` may contain `life_safety` (escalated during the call) and `safety_review` (a danger indicator was found
  in the transcript after the call, but the call was not escalated).

### `GET /api/conversations/{id}`

One call in full. `404` if the business has no such call, including when another business has it.

```json
{
  "id": "6f0c…",
  "startedAtUtc": "2026-11-30T15:00:00+00:00",
  "endedAtUtc": "2026-11-30T15:03:04+00:00",
  "durationSeconds": 184,
  "endedReason": "customer-ended-call",
  "callerNumber": "+15555550123",
  "outcome": "booked",
  "safetyFlags": [],
  "transcriptTruncated": false,
  "transcript": [
    { "speaker": "assistant", "text": "Thanks for calling…", "offsetSeconds": 0.4 },
    { "speaker": "caller", "text": "Water is coming through the ceiling.", "offsetSeconds": 3.1 }
  ],
  "summary": {
    "trade": "plumbing",
    "categoryId": "active_leak",
    "categoryLabel": "Active water leak",
    "urgency": "urgent",
    "safetyFlags": [],
    "escalatedRuleId": null,
    "answers": [ { "questionId": "leak_location", "label": "leak location", "value": "ceiling", "uncertain": false } ],
    "unansweredOptional": [],
    "technicianSummary": "Customer reports active water leak (plumbing); leak location: ceiling. …"
  },
  "appointment": {
    "id": "appt-p",
    "startLocal": "2026-11-30T14:00:00-06:00",
    "endLocal": "2026-11-30T16:00:00-06:00",
    "spoken": "Monday, November 30 at 2 PM",
    "status": "confirmed",
    "customerName": "Pat Caller",
    "customerPhone": "+15555550123",
    "serviceAddress": "1 Main St, Springfield 62701"
  },
  "lead": null,
  "notifications": [
    { "kind": "urgent_booking", "status": "sent", "sentAtUtc": "2026-11-30T15:02:10Z", "recipients": 1, "reason": null }
  ],
  "transfer": null,
  "order": null,
  "latency": { "turns": 2, "turnAverageMs": 1418, "turnMaxMs": 1892, "transcriberAverageMs": 334, "endpointingAverageMs": 101, "modelAverageMs": null, "voiceAverageMs": null }
}
```

- `summary` is **customer-reported**: what the caller said, never a diagnosis. Show it labelled that way.
- `transcriptTruncated: true` means the call was too long to store whole; the oldest turns were dropped.
- `appointment` times are in the business's time zone; `lead` is the callback request if one was taken.
- `notifications` are the call's alert emails to the business ([notifications.md](notifications.md)) and texts to the
  caller ([caller-confirmations.md](caller-confirmations.md)). Email kinds: `safety`, `urgent_booking`,
  `urgent_callback`, `transfer_requested` and `order_placed`. Text kinds: `booking_confirmation`,
  `callback_confirmation` and `order_confirmation`. `status` is `sending`, `sent`, `failed` or `skipped`. `reason`
  explains one not sent: `no_address`, `no_sender`, or a delivery failure (`unavailable`, `throttled`, `rejected`,
  `timeout`).
- `latency` is the call's turn timing from the voice platform ([manual-e2e-test.md](manual-e2e-test.md)), or `null`
  when the report had none. A `null` component was not measured: it is unknown, not 0 ms.
- `order` is a restaurant call's placed order ([phone-ordering.md](phone-ordering.md)), or `null`:

  ```json
  {
    "id": "8c1e…", "number": "C-101", "status": "placed", "pickupLocal": "2026-11-10T18:20:00-06:00",
    "lines": [ { "itemName": "Mango lassi", "quantity": 1, "choices": [], "note": "peanut allergy", "allergy": true, "lineTotalCents": 450 } ],
    "subtotalCents": 5650, "taxCents": 466, "totalCents": 6116, "taxRateBasisPoints": 825,
    "customerName": "Priya", "customerPhone": "+12175550142"
  }
  ```

  Money is in whole cents, the tax rate in basis points (825 is 8.25%). `allergy` is true when the note names an
  allergy, by the same rule as the kitchen email.
- `transfer` is the caller's request to speak to a person ([live-transfer.md](live-transfer.md)), or `null`:
  `{ "status": "transferring", "atUtc": "…", "reason": null }`. `status` is `transferring` (the call was handed to the
  transfer number; whether someone answered is not always known), `not_answered`, `failed` or `refused`; `reason` is
  for example `outside_hours`, `no_transfer_number`, `no_answer`, `busy`, `caller_hung_up` or `platform_failed`.

### `GET /api/settings`

The business's own settings, as the Settings page edits them (business-settings). `404` if the business has no
settings yet (it was never seeded).

```json
{
  "version": 4,
  "updatedAtUtc": "2026-11-10T15:02:11+00:00",
  "updatedBy": "self",
  "greetingAsSpoken": "Hi, you've reached the AI assistant for Main Street Home Services. Thanks for calling. How can we help today?",
  "limits": { "businessName": 100, "greeting": 300, "serviceAreaDescription": 500, "approvedGuidance": 2000, "additionalInstructions": 1000, "servicedPostalCodes": 500, "notificationEmails": 5 },
  "availableTrades": ["electrical", "hvac", "plumbing"],
  "settings": {
    "businessName": "Main Street Home Services",
    "timeZone": "America/Chicago",
    "hours": [ { "day": "monday", "opens": "08:00", "closes": "17:00" } ],
    "serviceAreaDescription": "Springfield and nearby towns",
    "servicedPostalCodes": ["62701", "62702"],
    "greeting": "Thanks for calling. How can we help today?",
    "approvedGuidance": "…",
    "additionalInstructions": "",
    "enabledTrades": ["plumbing", "hvac"],
    "notificationEmails": ["owner@example.com"],
    "transferNumber": "+12175550199",
    "transferHours": null
  }
}
```

- `updatedBy` is `self` (you saved last), `other` (another member did) or `null` (written by the `seed` command).
  Other members' user ids are never returned.
- `settings.businessType` is `home_services` or `restaurant` (business-types). It cannot be changed: a save naming
  another type is `400` on `businessType`. Restaurants have no `enabledTrades`.
- `settings.ordering` is a restaurant's phone-order settings ([phone-ordering.md](phone-ordering.md)), or `null` before
  they are first saved (the defaults then apply): `{ "acceptingOrders": true, "taxRateBasisPoints": 825,
  "prepMinutes": 20, "lastOrderMinutesBeforeClose": 15, "maxItems": 30, "maxTotalCents": 30000 }`. Home services
  cannot have it (`400` on `ordering`).
- `greetingAsSpoken` is what the assistant says first: the greeting, with the AI disclosure in front when it does not
  say it is an AI. It is built by the same code as the call.
- `hours` and `transferHours` are intervals in the business's time zone, `HH:mm`. A day with no interval is closed.
  `transferHours: null` means transfers follow the opening hours.

### `PUT /api/settings`

Saves all settings at once: `{ "version": 4, "settings": { …the settings object above… } }`. Text is trimmed and
blank list entries are dropped. An empty `transferNumber` means none. Leaving `ordering` out keeps the stored ordering
settings (so an older page cannot reset the tax rate). Changes apply from the next call.

- `200`: saved; the body is the `GET` shape at the new version.
- `400`: nothing saved. `errors` maps each field to its messages, with the field names of the profile validation
  (`hours[2]` is the third opening interval; `ordering.taxRateBasisPoints` and the like for ordering):
  `{ "title": "Some settings are not valid. Nothing was saved.", "errors": { "transferNumber": ["'555-0199' is not an E.164 phone number such as +12175550199."] } }`
- `409`: someone saved since `version`; nothing saved. `current` holds the `GET` shape of the saved settings.
- `404`: the business has no settings yet.

Each save is logged with the tenant, the member's user id, the new version and the names of the changed fields, never
their values. Re-running `seed` overwrites settings edited here ([local-development.md](local-development.md)).

### Team: `/api/team` (business-team)

The signed-in member's own business. Every member can read; only owners change.

| Endpoint | Does |
|---|---|
| `GET /api/team` | `{ "members": [{ "userId", "email", "role", "joinedAtUtc", "you" }], "invitations": [...] }`. Invitations are listed with `status`: `pending`, `accepted`, `revoked` or `expired`. |
| `POST /api/team/invitations` | Owners: `{ "email", "role": "staff" \| "owner" }`. Emails a join link. `201 { "invitation", "link" }`: the link is in this response only, once. `400` for a bad address; `409` if that address already has a pending invitation. |
| `POST /api/team/invitations/{inviteId}/resend` | Owners: a new link; the old one stops working. `409` if accepted or revoked. |
| `DELETE /api/team/invitations/{inviteId}` | Owners: revoke. `204`; `409` if accepted or revoked. |
| `DELETE /api/team/members/{userId}` | Owners: remove a member. They get `403` from their next request. `409` for the last owner. |

Admins have the same invitation endpoints for any business under `/api/admin/businesses/{id}/...`
(`team`, `invitations`, `invitations/{inviteId}/resend`, `invitations/{inviteId}`), where the role defaults to
`owner`.

### Joining: `/api/invitations`

Needs a valid token but no membership. Rate limited to 10 requests a minute per user, then `429`.

- `GET /api/invitations/preview?code=` → `{ "businessName", "role", "expiresAtUtc" }`.
- `POST /api/invitations/accept { "code" }` → `{ "tenantId" }`. The user is now a member of that business, with the
  invited role, or keeps owner if they already were one.

Any code that cannot be used (unknown, used, revoked or expired) gets the same `400`: "This invitation link is not
valid. It may have been used, revoked or expired. Ask for a new one."

If the token carries a verified `email` that is not the invited address, the answer is `400` "This invitation is for
another address. Sign in with o***@rapid.example to accept it.", and the invitation stays pending. Tokens without a
verified email can accept only where `Invitations:AllowUnverifiedEmail` is true (Development; startup refuses it
elsewhere).

Codes are 256-bit random values. Only their SHA-256 is stored, and neither codes nor addresses are logged.

### Menu: `/api/menu` (restaurant-menu)

Restaurants only: any other business gets `404` "Only restaurants have a menu." The menu format is in
[restaurant-menu.md](restaurant-menu.md). Prices are whole cents. Ids are given by the server for new entries (use
`ct_`, `it_`, `cg_` or `op_` plus 10 characters, or import), and never change.

| Endpoint | Who | Does |
|---|---|---|
| `GET /api/menu` | members | The live menu: `{ "version", "publishedAtUtc", "publishedBy", "menu", "soldOutToday": [itemId] }`. `version` is `null` before the first publish. |
| `GET /api/menu/draft` | members | `{ "version", "updatedAtUtc", "updatedBy", "menu", "changes": { "added", "changed", "removed", "count" }, "published", "liveVersion" }`. `changes` are item ids against the live menu. `published: true` means nothing new to publish. |
| `PUT /api/menu/draft` | owners | `{ "version", "menu" }`: the whole draft. `400` with `errors` by path (`categories[0].items[2].priceCents`); `409` with `current` if saved since. |
| `POST /api/menu/publish` | owners | `{ "draftVersion" }`. `200` with the live menu. `400` if invalid; `409` if the draft changed or is already published. |
| `GET /api/menu/versions` | members | The kept versions, newest first: `[{ "version", "publishedAtUtc", "publishedBy" }]`. |
| `POST /api/menu/versions/{n}/restore` | owners | `{ "draftVersion" }`: copies version `n` into the draft. `404` if not kept. |
| `PUT /api/menu/sold-out/{itemId}` | members | `{ "soldOut": true }`, or `false`. Today only, in the restaurant's time zone. `404` for an item not on the live menu. |
| `POST /api/menu/import` | owners | `{ "csv", "mode": "replace" or "add", "accept", "draftVersion" }`. Without `accept`, or with any problem: the preview `{ "menu", "categories", "items", "errors": [{ "row", "message" }] }`, and nothing is saved. With `accept` and no problems: the new draft. |

- **Who saved:** `updatedBy` and `publishedBy` are `self`, `other` or `platform`, never a member's id.
- **Admin area:** the same endpoints exist under `/api/admin/businesses/{id}/menu/...` for platform admins, audited as
  `Admin {id} menu published for business {t}: version 3` and similar.

### Orders and call backs (restaurants)

Members of a restaurant only; any other business gets `404`.

| Endpoint | What |
|---|---|
| `GET /api/orders?date=yyyy-MM-dd` | That local day (today by default): `{ date, timeZone, summary: { orders, revenueCents }, orders: [...] }`, newest first. |
| `POST /api/orders/{id}/status` | `{ status, version, reason? }`: the next status, or `cancelled` with `caller_cancelled`, `item_unavailable` or `other`. `409` with `{ current }` if changed on another screen. |
| `GET /api/callbacks` | Today's call back tasks, open first then newest first: `[{ id, conversationId, reason, label, note, orderNumber, customerName, phone, createdAtUtc, status, version, doneAtUtc }]`. |
| `POST /api/callbacks/{id}/done` | `{ version }`. `200` with the task; `409` with `{ current }` if already done on another screen; `404` if not this restaurant's. |

Reasons: `order_not_finished`, `person_not_reached` (created at the end of a call), `change_order`, `cancel_order`,
`other` (from the assistant's `request_callback`).

## Admin API (platform admins only)

`/api/admin/*` needs a valid token **and** a platform admin. Anyone else gets `403` "This needs a platform admin.",
including the owners of businesses. Admins are granted only by the developer command
`dotnet run --project src/DispatchAi.Api -- grant-admin <user>`, and removed with `revoke-admin <user>`. Being an
admin does not make anyone a member of a business: `/api/me` still answers `403` to an admin with no membership.

| Endpoint | Does |
|---|---|
| `GET /api/admin/businesses` | Every business, by name: `[{ "tenantId", "name", "createdAtUtc", "owners", "phoneNumber", "type" }]`. `owners: 0` means the owner has not joined yet. |
| `POST /api/admin/businesses` | `{ "id": "rapid-plumbing", "name": "Rapid Plumbing", "timeZone": "America/Chicago", "type": "home_services", "trades": ["plumbing"] }`. `type` is `home_services` (the default) or `restaurant`, and is fixed once created. Restaurants have no trades (`400` on `trades`). The settings start at Mon–Fri 08:00–17:00 and the greeting "Thanks for calling {name}. How can I help?". `201`; `400` with `errors` for `id` (3–40 lowercase letters, digits, hyphens), `name`, `timeZone`, `trades`; `409` if the id exists. |
| `GET`/`PUT /api/admin/businesses/{id}/settings` | The business's settings, exactly as `GET`/`PUT /api/settings`. Members see an admin's save as `updatedBy: "platform"`. `404` for an unknown business. |
| `PUT /api/admin/businesses/{id}/phone-number` | `{ "e164": "+12175550142", "providerNumberId": "<Vapi phone number id>" }`. Calls to that Vapi number now reach this business. `409` if another business has it. |

Every change is logged as `Admin {adminId} {action} for business {id}`, with the changed field names for settings. It
never includes values: no addresses, numbers or greetings.

## Vapi webhook

`POST /webhooks/vapi` receives every Vapi server message for every tenant (ADR 0002). It is not for other clients.

| Check (in order) | Failure |
|---|---|
| Rate limit (default 300 requests/minute) | `429` |
| `X-Vapi-Secret` matches `Vapi:WebhookSecret` or `Vapi:PreviousWebhookSecret` (constant-time) | `401`, before the body is read |
| Body at most 1 MB | `413` |
| Body is a JSON object | `400` |

Routing by message type (`assistant-request`, `tool-calls`, `end-of-call-report`) is added in tasks 6.5–6.6; any other
message type is acknowledged with `200 {}`.

## Health

`GET /health` returns `200 Healthy` once the app has started and its workflow definitions are loaded. It is anonymous.
