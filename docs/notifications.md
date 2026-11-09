# Alert emails to the business

When a call needs fast attention, the business gets an email while the call is still going on, so it does not have
to watch the dashboard. Design: `openspec/changes/urgent-lead-notifications/design.md`.

| Alert | When | Subject (example) |
|---|---|---|
| Safety | The call is escalated for safety (gas, carbon monoxide, fire, electrical danger) | `[SAFETY] Gas odor: call back now - Main Street Home Services` |
| Urgent booking | A booking is made for a problem of urgency `urgent` | `[URGENT] Booking: Active water leak, Tue 2 PM - Main Street Home Services` |
| Urgent callback | A callback request is taken for a problem of urgency `urgent` | `[URGENT] Callback request: Active water leak - Main Street Home Services` |

Requests of urgency `soon` or `routine` are not emailed. An escalated call gets only its safety alert.

The body has the problem, the summary (marked as reported by the customer), the name, the callback number, the address
and the booked time if known, and a link to the call in the dashboard. It never has the transcript or a recording.

Each alert is sent **at most once** per call. If sending fails, it is retried at the call's next tool call and when
the end-of-call report arrives. The call page in the dashboard shows each alert as sent (with the time) or not sent
(with the reason). Sending never delays the safety script: it has its own 1.5 s timeout inside the tool's budget.

All commands are bash, in WSL, from the repository root (`~/src/dispatch-ai`).

## 1. Addresses

A business has 0 to 5 addresses in its profile, `notificationEmails` in the seed file:

```json
"notificationEmails": ["owner@example.com"]
```

Run `dotnet run --project src/DispatchAi.Api -- seed` again after changing it. Without an address nothing is
emailed, each alert is recorded as "not sent: no notification address is set", and the dashboard shows a warning on
every page.

## 2. Settings

| Setting | Meaning | Default |
|---|---|---|
| `Notifications:Sender` | `folder` (local files), `ses` (Amazon SES), `fake` (tests only); unset: nothing is sent and alerts are recorded as "email sending is not set up" | unset; `folder` when started with `dotnet run` (launch profile) |
| `Notifications:OutboxDirectory` | Where `folder` writes; relative to the working directory | `outbox` |
| `Notifications:FromAddress` | The sender address; with SES it must be a verified identity | `alerts@dispatch-ai.local` |
| `Notifications:DashboardBaseUrl` | The dashboard's address, for the link in the email; unset: no link | `http://localhost:5173` in Development |
| `Notifications:SendTimeout` | Each send's own timeout | `00:00:01.500` |

The automated tests never use `folder` or `ses`: the suite passes with no sender configured, and the tests that check
emails use the in-memory fake.

## 3. Try it locally (Stage 1)

1. DynamoDB Local, the table and the demo business: [local-development.md](local-development.md), section 4. The demo
   business has the address `owner@example.com`.
2. Start the API: `dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099`. The launch profile sets
   `Notifications__Sender=folder`; `dotnet run` starts in the project folder, so files go to
   `src/DispatchAi.Api/outbox/`.
3. Make a call that escalates (for example say "I smell gas"), or send one escalating tool call to the webhook as the
   tests do. The API logs `Notification Safety on call <id> for tenant demo-main-street: Sent (1 address(es)).`
4. Open the newest file in `src/DispatchAi.Api/outbox/` in a text editor or any mail program (`.eml`).
5. **Delete the folder when you are done**: like `captures/`, it holds caller details.

Verified 2026-11-09: one escalating `intake_update` answered with the gas safety script in 0.4 s and wrote one
`.eml` to `owner@example.com` with the rule, the callback number and the dashboard link.

## 4. Stage 2: Amazon SES (with `deploy-aws-pilot`; needs owner approval)

Nothing here is set up yet. Creating AWS resources needs the owner's approval.

1. **Verify the sending identity** in SES, in the pilot's region: a domain (DNS records) or a single address. The
   `From` address must always be verified.
2. **Sandbox.** New SES accounts are in the sandbox per region: mail only **to verified addresses**, at most **200
   messages per 24 hours** and **1 per second** (AWS docs, checked 2026-11-09). Enough for the first pilot business if
   its addresses are verified too.
3. **Production access** is requested from the SES console or CLI and answered within 96 hours. Request it before
   adding businesses whose addresses cannot be verified.
4. **Permissions:** the Lambda role gets `ses:SendEmail` on the identity. Credentials and region come from the role;
   nothing is stored in configuration.
5. **Settings:** `Notifications:Sender=ses`, `Notifications:FromAddress=<verified address>`,
   `Notifications:DashboardBaseUrl=<dashboard address>`.

Cost: $0.10 per 1,000 emails ([cost-assumptions.md](cost-assumptions.md)). At the pilot volume, a few hundred alerts a
month cost a few cents.

## 5. Limits

- Email is not a pager: it can be read late or land in spam. SMS alerts are a later change.
- A failed alert is retried only on the call's own events. If the email service is down for the whole call and at the
  end-of-call report, the alert stays unsent and the dashboard says so. A timer-based retry is decided with
  `deploy-aws-pilot`.
