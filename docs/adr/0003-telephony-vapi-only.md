# ADR 0003: Telephony through Vapi only for the MVP

- **Status:** Accepted
- **Date:** 2026-10-27
- **Design reference:** D3. The full feature matrix is in [telephony.md](../telephony.md).

## Context

The MVP needs one inbound phone number per pilot tenant that reaches the AI receptionist. The project constraints
say no Twilio until a documented requirement justifies it. Vapi offers one free managed US number per account,
inbound only, with no payment method required (verified 2026-10-27).

## Decision

- Use the account's free Vapi-managed US number for inbound calls. No Twilio, no TwiML, no Twilio webhooks.
- Store phone numbers with `provider` and `providerNumberId`, so an imported number later needs no schema change.
- Keep telephony behind a port (`IVoicePlatformAdapter`). A messaging port (`IMessagingProvider`) will be added with
  the SMS change; it does not exist in this change.
- A business keeps its existing number and forwards it to ours at its own carrier. Nothing to build.

## Alternatives considered

- **Twilio number plus Twilio voice webhooks (TwiML)**, as in the earlier Gemini design. Adds a second provider,
  per-number rental, another webhook surface and A2P 10DLC work, all for features (SMS, outbound) the MVP defers.
- **Importing a number from Twilio, Telnyx, DIDWW or a SIP trunk into Vapi.** Needed for outbound calls, more than one
  number or SMS. Deferred to a later change that compares those providers on number rental, per-minute and
  per-message charges, carrier and 10DLC fees.
- **Porting each business's existing number.** Not offered by Vapi (unverified) and slow; call forwarding avoids it.

## Consequences

- A free number does not mean free calls: every minute costs Vapi's $0.05/min platform fee plus provider costs
  (STT, LLM, TTS). The deck estimates about $0.09/min in total; task 10.2 measures it.
- The base plan includes 1 number. **Re-check plan limits before onboarding a second pilot tenant.**
- No SMS confirmations, outbound callbacks or live transfers in the MVP. Callbacks are captured as flagged leads.
