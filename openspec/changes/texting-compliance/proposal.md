# Proposal

## Why

The company is registering for business texting (10DLC) as the brand **Calldeck AI** (Celestial AI LLC). Carriers
reject campaigns whose messages do not identify the registered sender, and, for consent given by voice, expect the
caller to hear that rates may apply and how to stop. Today a text starts only with the business's name ("Hyderabadi
House: ..."), and the assistant asks only "Would you like a text confirmation?".

## What Changes

- Every caller text starts with "<business> via Calldeck AI:" (order confirmed, order ready, booking, callback). The
  existing shortening (the business name, or a booking's address) keeps each text within two segments.
- The assistant asks for text consent in fixed words: "Would you like a text confirmation? Message and data rates may
  apply, and you can reply STOP anytime." (restaurant and service-business prompts).
- The website's SMS Terms quote the same words and show the same message format.
- Docs: the message examples, and the campaign form answer "embedded phone number: yes" (texts include
  "Questions? Call ...").

## Capabilities

### New Capabilities
- `caller-texts`: what a caller text says (sender identification, opt-out) and how consent is asked.

### Modified Capabilities

## Impact

`ConfirmationTexts`, the two assistant prompts, their tests, the website's SMS Terms, docs. Deploy: the pilot (API)
and the website, owner-approved. Texts are still off until the 10DLC campaign is approved.

## Out of scope

- The STOP/HELP keyword replies (configured at Telnyx; checked separately).
- Registering each restaurant as its own 10DLC brand.
