# Proposal: telnyx-texts

## Why

Twilio's A2P review has stalled with no answer from their support. The company has a Telnyx account with a toll-free
number. Telnyx costs about half per text ($0.004 local, $0.0055 toll-free, against about $0.0083), and the app's
texts already go through one replaceable sender.

## What Changes

- `TelnyxTextSender`, chosen with `Messaging:Sender = telnyx` and configured by `Messaging:Telnyx` (API key, sending
  number, optional messaging profile, timeout). Twilio stays; switching back is the same setting.
- Errors map to the existing failure classes; an opt-out (`40300` with a STOP or block-rule message) adds the number
  to the opt-out list, and no other error does.

## Impact

Infrastructure messaging only; docs (caller-confirmations, aws-pilot). Nothing in AWS until the key is stored and
the toll-free verification is approved.
