# Design: Caller confirmations by text message

## Context

See proposal.md. This change builds on `urgent-lead-notifications`: its at-most-once delivery record (claim, lease,
mark sent or failed, retry at later tool calls and the end-of-call report) is reused for caller texts, with new kinds
`booking_confirmation` and `callback_confirmation`. Voice stays on Vapi (owner decision 2026-10-30); the manager's
Twilio account is used for texts only.

## Goals / Non-Goals

**Goals:** a deterministic, consented, at-most-once confirmation text; no model-written content; nothing sent from a
developer's machine.

**Non-Goals:** two-way texting; per-business sender numbers; reminders.

## Decisions

### T1. The backend sends the text, not Vapi's SMS tool

Vapi has a built-in `sms` tool ("send SMS messages using a configured Twilio account", docs.vapi.ai/tools/default-tools,
checked 2026-11-09). We do **not** use it: the model would decide when to send and write the text, so a booking could be
"confirmed" by text before `book_appointment` succeeded, and the wording could promise things. Instead the backend sends
after the tool's own success, from stored facts, through the Twilio Messages API.

*Alternative:* the Vapi `sms` tool with a fixed message (still model-triggered, and Twilio-only configuration inside
Vapi). Rejected for the reasons above.

### T2. A text port with folder, Twilio and fake adapters

`ITextSender.SendAsync(to, body)` in Application; adapters selected by `Messaging:Sender`: `folder` (Stage 1, writes to
the git-ignored `outbox/` like the email sender), `twilio`, `fake` (tests). The Twilio adapter posts to the Messages
API with the account SID and auth token from User Secrets / Parameter Store, with a 1.5 s timeout. **Unverified (from
memory, checked when the owner provides the account):** the endpoint
`POST https://api.twilio.com/2010-04-01/Accounts/{AccountSid}/Messages.json` with `To`, `From` (or
`MessagingServiceSid`) and `Body`, basic authentication with the SID and token.

### T3. Consent is a tool argument, asked for by the prompt

`book_appointment` and `capture_lead` gain an optional boolean `textConfirmation`. The prompt's booking and callback
rules say: "Ask whether they would like a text confirmation to the number they are calling from; set
`textConfirmation` only if they say yes." No consent → no text. The consent is recorded on the confirmation record.
(Whether a transactional confirmation needs more than verbal consent is a legal question for the owner, recorded as an
owner check, not decided here.)

### T4. Message content

Composed from the stored appointment or lead and the profile, plain GSM-7 text, kept to two segments:

- Booking: "Main Street Home Services: your appointment is confirmed for Tuesday, November 10 at 2 PM at 1 Main
  Street, Springfield 62701. Questions? Call +1 401 684 6065. Reply STOP to opt out."
- Callback: "Main Street Home Services: we received your request and will call you back. Questions? Call … Reply STOP
  to opt out."

The business phone number is the tenant's Vapi number (its `PhoneNumberAssignment`).

### T5. Opt-out

An opt-out list per platform (`OPTOUT#{e164}`, platform item: one sender number for all tenants in the pilot), checked
before sending. Twilio's handling of STOP replies on long codes (automatic opt-out and the inbound webhook) is
**unverified**; the first version records opt-outs through Twilio's inbound-message webhook if the owner enables it,
and otherwise relies on Twilio's own blocking of opted-out numbers, mapping its "opted out" error to `not sent: opted
out`.

### T6. External prerequisites (owner)

**Verified 2026-11-09** (twilio.com/en-us/sms/pricing/us): US long code SMS $0.0083 per segment, carrier fees $0.0035
(AT&T) to $0.005 (Verizon, US Cellular) per outbound segment, a local number $1.15 a month, and "US A2P 10DLC is subject
to registration onboarding fees" (amounts on a separate page: **unverified**). A2P 10DLC brand and campaign
registration must be approved before texts are delivered reliably; approval time is **unverified** (expected days to
weeks).

## Risks / Trade-offs

- **[10DLC registration delays the feature in production]** → Everything is built and tested with the folder and fake
  senders; the Twilio adapter is switched on once registration is approved.
- **[One sender number for all businesses]** → Fine for a one-business pilot; several businesses need per-business
  brands/campaigns or numbers (later change).
- **[A caller says yes but the number is a landline]** → Twilio rejects it; the confirmation shows "not sent", the
  booking is unaffected.

## Migration Plan

Additive; no text is sent until `Messaging:Sender` is set. Rollback: unset it.

## Open Questions

- Per-business sender numbers when a second business joins (decided then).
