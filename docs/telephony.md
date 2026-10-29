# Telephony

This page covers what the MVP uses for phone calls, what Vapi provides on its own, and which future features need
an external telephony provider. The decision itself is recorded in
[ADR 0003](adr/0003-telephony-vapi-only.md).

Facts marked **verified** were checked against the official source on 2026-10-28. Re-check them before relying
on them for pricing or onboarding.

## MVP setup

- **One Vapi-managed US phone number**, inbound calls only. There is no Twilio account and no TwiML.
- The number has no saved assistant. Its server URL points at this backend's `POST /webhooks/vapi`, which builds
  the assistant for the tenant that owns the number on every call ([ADR 0004](adr/0004-assistant-built-per-call.md)).
- A business keeps its existing phone number and **forwards** it to the assigned number. Forwarding is set up at
  the business's own carrier, so there is nothing for us to build.
- Each number is stored with `provider` (`vapi` today) and `providerNumberId`, so numbers from other providers can
  be added later without a schema change.

## What Vapi provides on its own

| Capability | Vapi alone? | Status | Notes |
|---|---|---|---|
| Inbound calls on one free US number | **Yes** | Verified | "You get one free Vapi number, which you can request without adding a payment method." Free numbers "use US area codes, and only inbound calls are supported." |
| Speech-to-text, LLM and text-to-speech during the call | **Yes** | Verified | Providers are billed at cost (see costs) |
| Tool calls to our backend, and server messages (`assistant-request`, `end-of-call-report`) | **Yes** | Verified | Contract summarised in [ADR 0002](adr/0002-single-vapi-webhook.md) |
| A business forwarding its existing line to our number | **Yes** | — | Configured at the business's carrier |
| More than one number (a second pilot business) | Depends on the plan | Partly verified | The pricing page lists numbers included per plan (1 on the base plan). Earlier community posts said 10. **Check the Vapi dashboard before onboarding a second tenant.** |
| Outbound calls (for example missed-call callbacks) | **No** | Verified | "Outbound calls aren't supported on free Vapi numbers." Needs a number imported from a provider |
| International numbers or calls | **No** | Verified | Needs an imported number |
| SMS (confirmations, follow-up) | Not documented for Vapi numbers | Unverified | Assume a provider is needed, plus US A2P 10DLC registration |
| Porting a business's existing number | Not offered by Vapi | Unverified | Forwarding avoids the need |
| Live transfer to an on-call technician | Unknown for free numbers | Unverified | The MVP uses a flagged callback lead instead |

Vapi documents number import from **Twilio, Telnyx, DIDWW and SIP trunks**. For a Twilio import, you enter the
Twilio Account SID and Auth Token in Vapi (verified, docs.vapi.ai/phone-numbers/import-twilio).

## Costs

These are **not AWS costs**; they are charged by Vapi and its providers.

| Item | Price | Status |
|---|---|---|
| Vapi hosting | $0.05 per minute (base, no success package) | Verified, vapi.ai/pricing |
| Speech-to-text, LLM, text-to-speech | Provider cost passed through "with no markup" | Verified (the rates depend on the providers chosen) |
| Vapi telephony on Vapi numbers | Free | Verified |
| Concurrent calls included | 4 on the base plan; extra lines $10 per line per month | Verified |
| Starting credit | $5 for new accounts | Verified |
| All-in cost per minute | About $0.09 (startup deck estimate) | **Unverified.** Measured from real bills in milestone M9 |

**A free number does not make calls free.** Every minute of conversation is billed. At pilot volume, Vapi usage
is the dominant cost, far above AWS. For example, 1,500 calls × 3 minutes × about $0.09 ≈ $400 per month.

## When an external provider becomes necessary

A separate, approved change is required before adding any of these:

- outbound calls (callbacks, reminders);
- SMS confirmations or follow-up;
- more numbers than the plan includes, or customer-owned numbers;
- international coverage;
- live call transfer, if it turns out not to work on Vapi numbers.

That change must compare Vapi-supported providers (Twilio, Telnyx, DIDWW, SIP trunk) on their **full** cost:

- number rental per month;
- per-minute inbound and outbound charges;
- per-message SMS charges and carrier pass-through fees;
- A2P 10DLC brand and campaign registration fees, and any other regulatory fees;
- Vapi platform and AI usage, which is the same whichever carrier is used;
- how much setup and compliance work each one needs.

## Sources

- Vapi phone calling and free numbers: https://docs.vapi.ai/phone-calling.md
- Vapi Twilio import: https://docs.vapi.ai/phone-numbers/import-twilio
- Vapi pricing: https://vapi.ai/pricing
- Vapi server events and tools: https://docs.vapi.ai/server-url/events and https://docs.vapi.ai/tools/custom-tools
