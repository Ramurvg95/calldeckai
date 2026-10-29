# ADR 0003: Vapi-managed telephony only for the MVP

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D3. Details are in
  [telephony.md](../telephony.md).

## Context

The MVP needs inbound calls only. Verified 2026-10-28 (docs.vapi.ai/phone-calling): "You get one free Vapi
number, which you can request without adding a payment method." Free numbers "use US area codes, and only inbound
calls are supported." Outbound, international and custom use require importing a number from Twilio, Telnyx, DIDWW
or a SIP trunk.

## Decision

- Use the account's free Vapi-managed US number for inbound calls.
- Don't use Twilio, TwiML or Twilio webhooks.
- Store each phone number with `provider` and `providerNumberId`, so importing numbers later needs no schema
  change.
- Put telephony and messaging behind application interfaces.

## Alternatives considered

- **Import a Twilio number now.** This adds an account, monthly number rental and SMS registration (A2P 10DLC)
  work, with no benefit to an inbound-only MVP.
- **Twilio voice webhook with TwiML that streams audio to Vapi.** This puts our server in the audio path, adding
  latency and code we don't need.
- **Another provider (Telnyx, DIDWW, SIP trunk).** Same objection as Twilio. A later change will compare
  providers on their full cost.

## Consequences

- No Twilio account is needed for the MVP.
- **The free number does not make calls free:** each minute costs $0.05 in Vapi hosting, plus speech-to-text, LLM
  and text-to-speech provider costs.
- One free number supports one demo tenant. More tenants need plan numbers or imported numbers.
- Outbound callbacks, SMS, number porting and live transfer are deferred to separate approved changes.
