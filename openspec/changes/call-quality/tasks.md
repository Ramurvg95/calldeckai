# Tasks

- [x] 1.1 The matcher: dishes from name and options; options said with the dish; two-group words never guessed.
  Verify: unit tests (variants, implied options, the medium case) and an integration test ("mango lassi" is Lassi
  (Mango), "family hot chicken biryani"); break proofs.
- [x] 1.2 Pickup in minutes from now, and a refusal with the earliest time. Verify: unit tests of the durations,
  integration tests at 6:00 PM ("in 30 minutes", "half an hour", "in an hour", "in 10 minutes", "1 30"); break proofs.
- [x] 1.3 Returning callers: the store (`T#{t}` / `CUSTOMER#{e164}`, TTL a year), remembered after an order, offered in
  the prompt, the name cleaned. Verify: integration tests (offered to the same number only, not another number, not
  another restaurant; a new name replaces the old); unit tests of the cleaning and the prompt line; break proofs.
- [x] 1.4 Menu key terms for restaurant calls. Verify: unit tests (order, limit, valid for the platform) and an
  integration test on the assistant request; break proofs.
- [x] 1.5 The instructions: speaking style, names and spelling, unclear pickup times, suggestions and the
  `house_favourite` tag. Verify: unit tests that each rule is in the prompt; break proof.
  - *2026-11-18, all of 1.x:* 1,708 tests pass, build 0 warnings; web 265. Ten break proofs, each caught. Found
    while proving: the proof script restored files with their old time, so an incremental build kept a broken copy
    (two tests then failed on correct source); it now sets a fresh time, and the build was redone from touched files.
- [ ] 2.1 **AWS (owner-approved):** deploy, and real calls: a hard name (spelled), a second call from the same phone
  (name offered), "in 30 minutes", "mango lassi", "what do you recommend". Verify, recorded here.
