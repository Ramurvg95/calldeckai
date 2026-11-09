# Tasks

Implement after `urgent-lead-notifications` (it reuses the business alert); **archive after `mvp-first-call-journey`
and `urgent-lead-notifications`**. Each milestone leaves `dotnet build` (0 warnings) and `dotnet test` green.

## 1. M1: Profile and rules

- [ ] 1.1 Add the transfer number (E.164) and optional transfer hours to the profile, with validation, and to the seed
  file. Verify: validator tests (invalid number, overlapping hours) and a seed test.
- [ ] 1.2 Implement the transfer rules of design X2 as a pure function. Verify: unit tests for each spec scenario of
  "The backend decides whether a transfer is possible", including the business's time zone and the daylight-saving
  change.

## 2. M2: The tool

- [ ] 2.1 Add `controlUrl` to the typed tool-calls message (never logged or stored). Verify: contract test over the
  recorded fixtures (the sanitised control URL is read); log-capture test that it never appears in a log.
- [ ] 2.2 Add `transfer_to_person`: rules, lead and alert first (design X3), then the POST to the control URL with a
  1.5 s timeout; at most once per call. Verify: webhook tests with a stub control endpoint for "Transfer during business
  hours" (one POST with the configured number), "Outside transfer hours", "No transfer number configured",
  "Safety-escalated call is not transferred", "Destination in tool arguments ignored", "Duplicate delivery transfers
  once" and "Voice platform refuses the transfer".
- [ ] 2.3 Add the tool to the assistant and the prompt rule ("if the caller asks for a person, call
  `transfer_to_person`; never promise a transfer before it answers"). Verify: assistant builder and prompt tests.

## 3. M3: Record and dashboard

- [ ] 3.1 Record the transfer on the conversation (requested, made, refused with reason, not answered from the
  end-of-call report's ended reason). Verify: ingestion tests including "Transfer not answered".
- [ ] 3.2 Show it in the call detail. Verify: API and Vitest tests for "Dashboard shows the transfer", `npm run lint`,
  `npm run build`.

## 4. M4: Verification

- [ ] 4.1 Document the transfer settings and the real-call test. Verify: the documented local steps run as written.
- [ ] 4.2 **Owner and Claude:** a real call that asks for a person during transfer hours, with the owner's phone as the
  transfer number; record whether the free Vapi number can transfer, the ended reason, and the cost. If it cannot,
  stop and let the owner decide on importing a number. Verify: recorded in `docs/manual-e2e-test.md`.
- [ ] 4.3 Run the full quality gate and record the results. Verify: all pass.
