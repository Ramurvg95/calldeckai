# Design: Urgent lead notifications

## Context

See proposal.md for the motivation. What exists after `mvp-first-call-journey` (and `google-calendar-booking`):

- A **life-safety lead** is created by `LifeSafetyLeads.EnsureAsync` during the escalating `intake_update`, inside a
  short best-effort time slice so the safety script is never delayed; it is claimed once per call.
- **`capture_lead`** and **`book_appointment`** run once per `toolCallId` (`IToolResultStore`); the lead's urgency always
  comes from the intake engine; a booking's urgency is the session's (`SummaryBuilder`).
- **End-of-call ingestion** (`ConversationIngestionService`) stores outcome, flags and transcript after every call.
- There is **no background worker**: in Stage 2 the API runs on Lambda, invoked only by requests.
- Business profiles come from the seed file; there is no profile editor in the dashboard.

## Goals / Non-Goals

**Goals:**

- A safety escalation reaches the business by email within seconds, without touching the caller's experience.
- Every notification is sent at most once, and a failure is retried and, if it persists, visible.
- Nothing is sent from a developer's machine: Stage 1 writes messages to a local folder.

**Non-Goals:**

- Guaranteed delivery (email can land in spam or be delayed; SMS or calling is a later change).
- Retries on a timer: retries happen on the call's own later events only (see Risks).

## Decisions

### N1. An email port with folder, SES and fake adapters

`IEmailSender.SendAsync(EmailMessage)` in Application (plain-text email: to, subject, body). Adapters in
Infrastructure, chosen by `Notifications:Sender`:

- `folder` (Stage 1 default): writes each message as a `.eml` file to `outbox/` (git-ignored, like `captures/`, because
  it holds caller details). The owner can open them in any mail program.
- `ses` (Stage 2): Amazon SES API v2 `SendEmail` through `AWSSDK.SimpleEmailV2`.
- `fake` (tests): records messages; switches for slow and failing.
- unset: notifications are recorded as "not sent: no sender configured".

*Alternatives:* SMTP to a local mail catcher (an extra tool to install for little gain); SNS email subscriptions
(recipients must confirm a subscription, and the message cannot be formatted per call).

**Verified 2026-11-09** (aws.amazon.com/ses/pricing): $0.10 per 1,000 outbound emails on the default (à la carte)
plan; fixed-fee plans and dedicated IPs are optional and not used. (docs.aws.amazon.com/ses, "Request production
access"): new accounts are in the **sandbox** per region: mail only **to verified addresses**, at most **200 messages
per 24 hours** and **1 per second**; production access is requested from the console or CLI and answered within
96 hours; the "From" identity must always be verified.

### N2. One notification record per call and kind, claimed before sending

`T#{tenant}` / `NOTIFY#{conversationId}#{kind}` with `kind` in `safety`, `urgent_booking`, `urgent_callback`, a
`status` (`sending`, `sent`, `failed`, `skipped`), the attempt count, the time sent, and the failure reason class (never
the message). Sending:

1. Create the record with `attribute_not_exists` and status `sending` plus a lease time (30 s). A second delivery finds
   the record and does nothing: at most once.
2. Send; on success set `sent` with the time; on failure set `failed` (conditional on still holding the lease).
3. A retry takes over a `failed` record (or a `sending` one whose lease expired) with a conditional update, then sends.

This mirrors the tool idempotency of AP13, but per notification kind rather than per tool call, so the triggering
tool's own duplicates and the end-of-call catch-up cannot send twice.

### N3. Where notifications are triggered

| Trigger | Kind | When |
|---|---|---|
| A call is escalated for safety | `safety` | Right after the life-safety lead, in the same best-effort slice of the tool budget (design C3 of the MVP: never delays the script) |
| `capture_lead` stores a lead with urgency `urgent` | `urgent_callback` | After the lead is linked to the call |
| `book_appointment` confirms a booking whose session urgency is `urgent` | `urgent_booking` | After the confirmation (and after the calendar event, if a calendar is connected) |
| Any later tool call of the same call | (all) | Retries `failed` notifications of the call |
| The end-of-call report | (all) | Retries `failed` ones, and creates any that should exist but do not (for example, the escalation happened while storage was down, so neither the lead nor the notification was recorded during the call) |

Each in-call send has its own timeout (default 1.5 s) inside the tool's 4 s budget; the safety path uses the existing
best-effort slice, so the caller's script is never late.

### N4. The message

Plain text, short enough to read on a phone lock screen:

- Subject: `[SAFETY] Gas odour: call back now` / `[URGENT] Booking: Active water leak, Tue 2 PM` /
  `[URGENT] Callback request: Active water leak`, followed by the business name.
- Body: what happened, the problem summary (the intake's technician summary, marked customer-reported), the callback
  number (in full: the business must call it), the address if known, the booked time in the business's time zone, and
  a link to the call in the dashboard (`Notifications:DashboardBaseUrl` + `/conversations/{id}`).
- No transcript and no recording link.

The email holds caller details by design (it goes to the business that owns the call); they are never logged, and the
`outbox/` folder is git-ignored.

### N5. Status visible in the dashboard

The conversation detail API gains `notifications: [{ kind, status, sentAtUtc, reason }]` and the detail page shows
"Email alert sent at 10:05 to 2 addresses" or "Email alert not sent: delivery failed" / "no notification address".
`/api/me` gains `notificationsConfigured`, so the layout can show a banner while a business has no address.

### N6. Profile field

`BusinessProfile.NotificationEmails` (`IReadOnlyList<string>`, default empty): 0–5 addresses, each a valid address of
at most 254 characters, no duplicates (case-insensitive). Validated with the rest of the profile; set in the seed file.

## Risks / Trade-offs

- **[A failed email is only retried on the call's own events]** → If the email service is down for the whole call and
  at the end-of-call report, the alert stays unsent; the dashboard shows it. A timer-based retry (EventBridge) is a
  Stage 2 option, decided with `deploy-aws-pilot`.
- **[Email is not a pager]** → It may be read late or land in spam. The subject line marks safety and urgency; SMS
  follows as a separate change once a provider is chosen.
- **[SES sandbox]** → Until production access is granted, only verified recipient addresses receive mail (200 a day).
  Enough for the pilot's first business if its addresses are verified; production access is part of the AWS pilot.
- **[Caller details in the outbox folder]** → Git-ignored; the developer deletes it when done, like `captures/`.

## Migration Plan

Additive. Profiles without addresses keep working; their calls are marked "not notified: no address". The seed file
gains the demo business's address. Rollback: remove the addresses (no emails), or set `Notifications:Sender` to empty.

## Open Questions

- Whether to add a timer-based retry in Stage 2 (decided with `deploy-aws-pilot`, using measured failure rates).
