# Tasks

Implement after `urgent-lead-notifications` (it reuses that change's delivery records); **archive after
`mvp-first-call-journey` and `urgent-lead-notifications`**. Each milestone leaves `dotnet build` (0 warnings) and
`dotnet test` green.

## 1. M1: Text port and senders

- [ ] 1.1 Add `ITextSender` with the folder sender (`outbox/`) and a fake. Verify: tests that the folder sender writes
  one readable file per text; the fake records texts and can fail or be slow.
- [ ] 1.2 Add the opt-out list (`OPTOUT#{e164}`, new allow-listed platform prefix) and its check. Verify: store tests;
  the platform-prefix tests updated; an opted-out number is reported as such.

## 2. M2: Consent and message content

- [ ] 2.1 Add `textConfirmation` to the `book_appointment` and `capture_lead` arguments and the consent rule to the
  prompt. Verify: argument parser tests (missing, false, true, non-boolean); prompt test for the rule.
- [ ] 2.2 Compose the booking and callback texts (design T4). Verify: unit tests for spec scenarios "Booking
  confirmation text" and "Callback confirmation text" (local time, no callback time, no prices, opt-out wording, at most
  two GSM-7 segments).

## 3. M3: Sending in the call

- [ ] 3.1 Send after a confirmed booking and a stored callback request when consented, at most once, through the
  delivery records of `urgent-lead-notifications`. Verify: webhook tests "Caller agrees to a text", "Caller declines",
  "Duplicate delivery sends one text", "Text service down" (answer within the budget, retried later) and "Opted-out
  caller".
- [ ] 3.2 Log safety and the status on the call (detail API and page). Verify: log-capture test (no body, number
  masked); API and Vitest tests for sent, declined, failed and opted out.

## 4. M4: Twilio adapter, documentation and verification

- [ ] 4.1 Add the Twilio adapter behind `Messaging:Sender = twilio` (plain `HttpClient`, 1.5 s timeout). Verify: unit
  tests with a stub handler for the request and for the error classes (invalid number, opted out, throttled, 5xx,
  timeout); no test calls Twilio.
- [ ] 4.2 Document local use, the owner's Twilio setup (number, A2P 10DLC brand and campaign, credentials in User
  Secrets) and the cost rows. Verify: the local steps run as written; the full suite passes with no text service
  configured.
- [ ] 4.3 **Owner:** provide the Twilio number and complete A2P 10DLC registration; **owner and Claude:** one real call
  that books with consent and receives the text. Verify: recorded in `docs/manual-e2e-test.md`.
- [ ] 4.4 Run the full quality gate and record the results. Verify: all pass.
