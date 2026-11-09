# Proposal: Caller confirmations by text message

## Why

A caller who books by phone hears the time once and has nothing to look at afterwards; a caller who asks for a callback
does not know whether the request arrived. The owner asked (2026-11-09) for the customer to receive a confirmation.
For a phone caller the natural channel is a text message to the number they called from.

## What Changes

- After a booking is confirmed, and after a callback request is stored, the system **texts the caller a
  confirmation**, if the caller agreed when the assistant asked ("Would you like a text confirmation to this
  number?").
- The message is **written by our backend**, not by the AI model: the business name, what was confirmed (the booked
  time in the business's time zone and the address, or "we'll call you back"; never a promised callback time), the
  business's own phone number, and opt-out wording.
- Each confirmation is **sent at most once** per call and kind, retried at the call's later events like business
  notifications, and its status is shown on the call in the dashboard.
- Text sending sits behind a port with three adapters: a **local folder** (Stage 1: nothing is sent), **Twilio** (the
  manager's existing account, owner decision of 2026-10-30), and a fake for tests.
- The tool contract gains an optional `textConfirmation` argument on `book_appointment` and `capture_lead`; the prompt
  tells the assistant to ask before setting it.

## Out of scope

- Texts for safety escalations (the spoken script and the business alert cover them; a text could be read late and
  must not replace calling 911).
- Reminders, rescheduling or cancelling by text, and two-way SMS conversations (replies other than opt-out keywords
  are ignored).
- Email confirmations to callers (the assistant would have to take an email address by voice).
- Sending from per-business numbers; the pilot sends from one platform number.
- Moving voice to Twilio (the owner kept Vapi for voice on 2026-10-30).

## Capabilities

### New Capabilities

- `caller-confirmations`: when the caller is texted, consent, message content, delivery at most once with retries,
  opt-out, and status visibility.

### Modified Capabilities

None in `openspec/specs/` yet (the tool contract lives in the unarchived `mvp-first-call-journey`); the additions are
written into `caller-confirmations`. **Archive after `mvp-first-call-journey` and `urgent-lead-notifications`** (it
reuses that change's at-most-once delivery records).

## Impact

- **Code:** a text-message port and adapters; confirmation records next to the business notifications; the two tools'
  new argument and hooks; the prompt; the conversation detail API and page.
- **External accounts:** a Twilio number able to send SMS, and **US A2P 10DLC registration** (brand and campaign),
  which carriers require for app-to-person texts from local numbers and which takes time to approve (owner task).
- **Cost:** Twilio US long code SMS $0.0083 per segment plus a carrier fee of $0.0035–0.005 per segment; a local number
  $1.15 a month (Twilio pricing page, checked 2026-11-09). 10DLC registration fees: not on that page, **unverified**.
  At the pilot's volume (a few hundred texts a month) a few dollars a month, most of it the number.
