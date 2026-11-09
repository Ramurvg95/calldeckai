# Proposal: Urgent lead notifications

## Why

The MVP shows urgent and safety-escalated calls only in the dashboard. A plumber on a job does not watch a dashboard,
so a caller with a gas smell or an active leak can wait hours for a callback. The MVP design records this as a risk
that "must be solved before a real pilot customer" (design, risks). This change tells the business straight away, by
email, whenever a call needs fast attention.

## What Changes

- A business profile gets **notification email addresses** (one to five), set through the seed file like the rest of
  the profile in the MVP.
- The system **emails the business immediately** when a call:
  - is **escalated for safety** (sent as soon as the escalation happens, during the call, without delaying the safety
    script for the caller);
  - produces an **urgent** callback request or an **urgent** booking.

  Routine and "soon" calls are not emailed; they stay in the dashboard.
- Each notification is **sent at most once** per call and kind, and **retried** at the next opportunity (a later tool
  call of the same call, or the end-of-call report) if sending failed. A notification that could not be sent is shown
  on the call in the dashboard.
- The email carries what the business needs to act: the reason (safety, urgent booking or urgent callback), the
  problem summary, the caller's callback number, the address if known, the booked time if any, and a link to the call
  in the dashboard.
- Email sending sits behind a port with three adapters: a **local folder** (Stage 1: messages are written to a
  git-ignored `outbox/` folder, nothing is sent), **Amazon SES** (Stage 2), and a fake for tests.
- Docs and cost entries for SES.

## Out of scope

- SMS, push and voice-call alerts (SMS needs a provider and A2P 10DLC registration: a separate decision and change).
- A dashboard editor for the notification addresses (the seed file sets them, as for the rest of the profile).
- Per-user notification preferences, quiet hours, escalation chains ("if nobody opens it in 10 minutes, call…").
- Emails to callers (confirmations or reminders).
- Creating SES identities or requesting SES production access in AWS (part of `deploy-aws-pilot`, with the owner's
  approval).

## Capabilities

### New Capabilities

- `business-notifications`: telling the business about calls that need fast attention: when, to whom, what the message
  contains, delivery at most once with retries, and failure visibility.

### Modified Capabilities

None in `openspec/specs/` yet: `business-profile` and `conversation-history` are still part of the unarchived
`mvp-first-call-journey`. Their additions here (the notification addresses, the notification status on a call) are
written into `business-notifications`. **Archive this change only after `mvp-first-call-journey`.**

## Impact

- **Code:** profile field and validation; a notification service and store (`T#{t}` / `NOTIFY#…`); hooks where a
  life-safety lead, an urgent lead and an urgent booking are created, and at end-of-call ingestion (retry); an email
  port with a folder, an SES and a fake adapter; the notification status in the conversation detail API and page.
- **Dependencies:** `AWSSDK.SimpleEmailV2` for the SES adapter (pinned, at least two weeks old), used only in Stage 2.
- **Cost:** Stage 1 none. Stage 2 Amazon SES at $0.10 per 1,000 emails (verified 2026-11-09); at the pilot's volume a
  few hundred emails a month, so cents. No fixed cost.
