# Tasks

- [x] 1.1 `TelnyxTextSender`, its options and the `telnyx` setting. Verify: unit tests against a stub (the request,
  the profile, every error class including both meanings of 40300, timeout, unreachable, missing settings, the
  setting wiring); break proofs (7, each caught). Gate: 1,738 .NET tests, 0 warnings. Docs: caller-confirmations,
  aws-pilot.
- [ ] 2.1 **Owner:** the messaging profile (API v2) assigned to the number, toll-free verification approved, the API key
  stored in Parameter Store. **AWS (owner-approved):** the From number and `Messaging/Sender = telnyx`; a real order
  with a text. Verify, recorded here: the text arrives; a STOP reply then refuses the next text as opted out.
