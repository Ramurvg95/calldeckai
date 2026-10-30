# Telephony

The MVP uses **Vapi only**: the account's one free Vapi-managed US number receives inbound calls. Twilio, TwiML and
Twilio webhooks are not used. The decision and alternatives are in
[ADR 0003](adr/0003-telephony-vapi-only.md).

## What Vapi documents (verified 2026-10-27)

Sources: <https://docs.vapi.ai/phone-calling> and <https://vapi.ai/pricing>.

- "You get one free Vapi number, which you can request without adding a payment method."
- Free numbers "use US area codes, and only inbound calls are supported."
- Outbound, international and custom use require importing a number from Twilio, Telnyx, DIDWW or a SIP trunk.
- Pricing: hosting is $0.05/min; provider costs (STT, LLM, TTS) are passed through without markup; Vapi telephony is
  free.
- The base plan includes 1 number and 4 concurrent calls. Extra lines are $10/line/month. New accounts get $5 in
  credit.

**A free number does not mean free calls.** Every minute costs the $0.05 platform fee plus provider costs. The deck
estimates about $0.09/min in total; task 10.2 confirms it from real bills.

## Feature matrix

| Feature | Vapi alone? | Notes |
|---|---|---|
| Inbound calls on 1 US number | **Yes** (verified) | This is the MVP. |
| Tool calling and server webhooks | **Yes** (verified) | |
| A business forwarding its existing line to our number | **Yes** | Set up at the business's own carrier; nothing to build. |
| More than 1 number (more pilot tenants) | Depends on the plan, or needs an imported number | The pricing page lists numbers per plan. Earlier community posts said 10; the official page now says 1. **Re-check before onboarding a second tenant.** |
| Outbound calls (callbacks) | **No.** Needs an imported provider number (verified) | Deferred. |
| SMS (confirmations, follow-up) | Not documented for Vapi numbers (unverified) | Assume a provider is needed, plus A2P 10DLC registration. Deferred. |
| Porting a business's existing number | Not offered by Vapi (unverified) | Forwarding avoids porting. Deferred. |
| Live transfer to an on-call technician | Unverified for free numbers | Deferred. The MVP uses a flagged callback lead instead. |

## How numbers are stored

Each phone number is stored with `provider` and `providerNumberId` (access pattern AP1, `PHONE#{provider}#{id}`) and a
separate E.164 uniqueness item (AP2). Importing a Twilio or Telnyx number later therefore needs no schema change.

## Later comparison

When SMS, outbound calls or customer-owned numbers are needed, a separate change will compare Twilio, Telnyx and the
other providers Vapi supports on number rental, per-minute and per-message charges, carrier and 10DLC fees, and AI
usage.
