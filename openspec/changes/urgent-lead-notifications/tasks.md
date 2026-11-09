# Tasks

Builds on `mvp-first-call-journey` (implemented); **archive this change only after that one**. Each milestone leaves
`dotnet build` (0 warnings) and `dotnet test` (with DynamoDB Local) green.

## 1. M1: Profile addresses, email port and notification store

- [ ] 1.1 Add `BusinessProfile.NotificationEmails` with validation (design N6) and the demo address in the seed file.
  Verify: profile validator tests for "Invalid notification address rejected", the limit of five, duplicates in
  different case; seed test that the demo business has one address.
- [ ] 1.2 Add `IEmailSender` and the folder sender (`outbox/`, git-ignored) and a fake sender. Verify: tests that the
  folder sender writes one readable `.eml` per message with the subject and body; `git check-ignore outbox` succeeds.
- [ ] 1.3 Add the notification store (`T#{t}` / `NOTIFY#{conversationId}#{kind}`, design N2: claim, lease, mark sent or
  failed, take over a failed or expired one). Verify: store tests for a second claim being refused, concurrent claims
  (one wins), take-over of a failed record, no take-over of a live lease, and another tenant's record not found.

## 2. M2: The notification service

- [ ] 2.1 Compose the three messages (design N4) and send them at most once to the tenant's addresses, recording the
  outcome; no address → `skipped`. Verify: unit tests for each message's subject and body (callback number, address,
  local booked time, dashboard link, no transcript), and for spec scenario "No address configured".
- [ ] 2.2 Retry: send every `failed` notification of a call, and create missing ones from the call's facts. Verify:
  tests that a failed notification is sent once on retry, that a sent one is never resent, and that a missing safety
  notification is created from an escalated session.

## 3. M3: Triggers in the call

- [ ] 3.1 Safety: notify right after the life-safety lead, inside the escalation's best-effort slice. Verify: webhook
  tests for "Gas odour escalates" (the fake receives one safety email to the tenant's address) and "Email service down
  during an escalation" (the script still arrives within the budget; the notification is `failed`).
- [ ] 3.2 Urgent callback and urgent booking: notify after `capture_lead` and `book_appointment` when the urgency is
  `urgent`. Verify: webhook tests "Urgent booking", "Urgent callback request" and "Routine request not emailed".
- [ ] 3.3 Retries at later tool calls and at the end-of-call report. Verify: tests "Failed notification sent at the end
  of the call" and "Duplicate deliveries send one email" (including two concurrent deliveries).
- [ ] 3.4 Tenant isolation and log safety. Verify: tests "Another tenant's addresses never used" and "Logs carry no
  caller details" (log capture at every level).

## 4. M4: Dashboard

- [ ] 4.1 Add `notifications` to the conversation detail API and `notificationsConfigured` to `/api/me`. Verify: API
  tests for both, including another tenant's call returning 404 as before.
- [ ] 4.2 Show the notification status on the call page and a banner when no address is set. Verify: Vitest tests for
  sent, failed and "no address", `npm run lint`, `npm run build` (bundle secret scan passes).

## 5. M5: SES adapter, documentation and verification

- [ ] 5.1 Add the SES adapter (`AWSSDK.SimpleEmailV2`, a version published at least two weeks earlier) behind
  `Notifications:Sender = ses`. Verify: unit tests with a stubbed SES client for the request (from, to, subject, body)
  and for throttling and errors mapping to a failed send; no test calls AWS.
- [ ] 5.2 Document local use (the `outbox/` folder), the Stage 2 SES setup (verified identity, sandbox limits,
  production access) and add the SES rows to `docs/cost-assumptions.md`. Verify: the local steps run as written, and
  the full suite passes with no email service configured (spec "No email leaves the machine in tests").
- [ ] 5.3 Run the full quality gate (`dotnet build`, `dotnet test`, `npm run lint`, `npm test`, `npm run build`) and
  record the results. Verify: all pass.

## Workflow follow-up

- `deploy-aws-pilot`: verify the sending identity in SES, request production access (owner approval), grant the Lambda
  role `ses:SendEmail`, and decide on a timer-based retry.
- Later, a separate change: SMS alerts, after a provider comparison.
