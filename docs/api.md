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
`dotnet user-jwts` (see [local-development.md](local-development.md)). In Stage 2 they come from Cognito.

Errors are [RFC 9457 problem details](https://www.rfc-editor.org/rfc/rfc9457) (`application/problem+json`). Enum
values are lowercase snake_case strings, for example `"urgent"`, `"safety_escalated"`.

### `GET /api/me`

The signed-in user and the business the request acts for. `timeZone` (IANA) is the business's time zone: show
times in it. `businessName` and `timeZone` are `null` if the business has no profile yet. `notificationsConfigured`
is `false` while the business has no address for alert emails: show a warning.

```json
{ "userId": "demo-owner", "tenantId": "demo-main-street", "businessName": "Main Street Home Services", "timeZone": "America/Chicago", "notificationsConfigured": true }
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

- `afterHours`: calls that started outside the business's opening hours.
- `averageReplyMs`: the mean of the calls' average reply times, over calls with measured timing. It is `null` without
  any.
- `perDay`: always 7 entries, oldest first, including days without calls.
- `followUp`: at most 10, newest first, each call once with its first reason:
  1. `safety_escalated`;
  2. `transfer_not_answered`;
  3. `alert_not_sent` (an alert email failed, or there is no address);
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
- `outcome` is one of `safety_escalated`, `booked`, `lead_captured`, `info_only`, `abandoned`, or `null` while the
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
  "latency": { "turns": 2, "turnAverageMs": 1418, "turnMaxMs": 1892, "transcriberAverageMs": 334, "endpointingAverageMs": 101, "modelAverageMs": null, "voiceAverageMs": null }
}
```

- `summary` is **customer-reported**: what the caller said, never a diagnosis. Show it labelled that way.
- `transcriptTruncated: true` means the call was too long to store whole; the oldest turns were dropped.
- `appointment` times are in the business's time zone; `lead` is the callback request if one was taken.
- `notifications` are the call's alert emails to the business ([notifications.md](notifications.md)): `kind` is
  `safety`, `urgent_booking`, `urgent_callback` or `transfer_requested`; `status` is `sending`, `sent`, `failed` or `skipped`. `reason`
  explains one not sent: `no_address`, `no_sender`, or a delivery failure (`unavailable`, `throttled`, `rejected`,
  `timeout`).
- `latency` is the call's turn timing from the voice platform ([manual-e2e-test.md](manual-e2e-test.md)), or `null`
  when the report had none. A `null` component was not measured: it is unknown, not 0 ms.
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
- `greetingAsSpoken` is what the assistant says first: the greeting, with the AI disclosure in front when it does not
  say it is an AI. It is built by the same code as the call.
- `hours` and `transferHours` are intervals in the business's time zone, `HH:mm`. A day with no interval is closed.
  `transferHours: null` means transfers follow the opening hours.

### `PUT /api/settings`

Saves all settings at once: `{ "version": 4, "settings": { …the settings object above… } }`. Text is trimmed and
blank list entries are dropped. An empty `transferNumber` means none. Changes apply from the next call.

- `200`: saved; the body is the `GET` shape at the new version.
- `400`: nothing saved. `errors` maps each field to its messages, with the field names of the profile validation
  (`hours[2]` is the third opening interval):
  `{ "title": "Some settings are not valid. Nothing was saved.", "errors": { "transferNumber": ["'555-0199' is not an E.164 phone number such as +12175550199."] } }`
- `409`: someone saved since `version`; nothing saved. `current` holds the `GET` shape of the saved settings.
- `404`: the business has no settings yet.

Each save is logged with the tenant, the member's user id, the new version and the names of the changed fields, never
their values. Re-running `seed` overwrites settings edited here ([local-development.md](local-development.md)).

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
