# Tasks

## 1. Texts and consent

- [x] 1.1 `ConfirmationTexts`: "<business> via Calldeck AI:" on all four texts, two segments kept (shorten the name or
  address only). Verify: unit tests for each text, a long name, segments; break proofs; the full .NET gate.
  Done: all four texts; 3 new tests, 7 expectations updated (unit, integration); a typical order confirmation is
  still 1 segment (156 characters). Break proofs: brand dropped (9 failed), callback not shortened (1).
- [x] 1.2 Prompts (restaurant and service business): the fixed consent words. Verify: prompt tests; break proof.
  Done: both prompts; prompt tests for each. Break proofs: restaurant words (1 failed), service words (3).
- [x] 1.3 Website SMS Terms and docs match (consent words, message format, "embedded phone number: yes"). Verify: site
  tests; the built page.
  Done: SMS Terms and home page quote the words, samples "[Restaurant name] via Calldeck AI"; caller-confirmations
  doc has the registration section (embedded phone number yes, links no). Break proofs: site words (1), site samples
  (1). Gate: 1,793 .NET tests passed, 0 warnings.

## 2. Deploy

- [ ] 2.1 **AWS (owner-approved):** deploy the pilot and the website. Verify: the live assistant's prompt contains the
  consent words (read from Vapi's assistant request in the logs or a test call); the live SMS Terms page.
  Progress 2026-11-30 (owner-approved): pilot deployed (17 s; function updated 19:11 UTC, /health 200; the published
  prompts contain the words); website deployed (33 s), live SMS Terms and home page show the words and the
  "[Restaurant name] via Calldeck AI" samples. Remaining: a test call to hear the consent question.
