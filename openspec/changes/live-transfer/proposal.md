# Proposal: Live transfer to a person

## Why

Some callers want a person, not an assistant: an upset customer, a question outside the intake, a returning job. Today
the assistant can only take a callback. The owner asked (2026-11-09) that when a caller asks for a representative, the
system checks whether someone can take the call and connects them.

## What Changes

- The assistant gets a **`transfer_to_person` tool**. When the caller asks for a person, the assistant calls it; the
  backend **checks** whether a transfer is possible right now, and if it is, **tells Vapi to transfer the call**.
- The check is the backend's, never the model's:
  - the business has a transfer number configured;
  - it is within the business's transfer hours (by default its opening hours);
  - the call is not escalated for safety (the safety script and ending the call stand);
  - the call has not already had a transfer attempt.
- **Before transferring, a callback lead is stored** with what is known, so a transfer nobody answers still reaches the
  business; and the business's urgent-alert email (from `urgent-lead-notifications`) is reused for "transfer
  requested".
- If a transfer is not possible, the tool says why and the assistant offers a callback instead.
- The call record shows that a transfer was requested, made or refused, and the dashboard shows it.
- The profile gains the transfer number and optional transfer hours (set in the seed file).

## Out of scope

- Choosing among several people (hunt groups, round robin, on-call rotations), and checking a person's real-time
  availability (presence) rather than hours.
- Warm transfers in which the assistant briefs the person first (a later step, once blind transfer is proven on our
  number).
- Transfers for safety-escalated calls.
- Moving voice to another provider.

## Capabilities

### New Capabilities

- `live-transfer`: when a caller may be connected to a person, how the backend decides, how the transfer is made, and
  what happens when it is not possible or not answered.

### Modified Capabilities

None in `openspec/specs/` yet (the tool contract and the business profile live in the unarchived
`mvp-first-call-journey`); the additions are written into `live-transfer`. **Archive after `mvp-first-call-journey`
and `urgent-lead-notifications`.**

## Impact

- **Code:** the new tool and its handler, the call's control URL in the typed Vapi messages, profile fields, conversation
  record fields, prompt rules, dashboard detail.
- **Telephony:** a transfer makes an outbound leg. Vapi's free numbers do not support outbound calls (Vapi docs,
  checked 2026-11-09); whether a transfer counts as outbound on our free number is **unverified** and is tested on a
  real call. If it does not work, the number must be imported from a provider (the manager's Twilio account), which is
  an owner decision with a monthly cost.
- **Cost:** transferred minutes are billed for the outbound leg; amounts **unverified** until the real-call test.
