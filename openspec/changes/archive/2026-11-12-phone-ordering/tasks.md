# Tasks

Builds on `business-types` and `restaurant-menu`; **archive after them**. Each milestone leaves `dotnet build` (0
warnings), `dotnet test`, `npm run lint`, `npm test` and `npm run build` green. No new dependency. Each behaviour's
test is shown to fail with the code broken on purpose, then the code restored.

## 1. M1: Settings and prices

- [x] 1.1 Add the ordering settings (P1) with validation, to the settings API. Verify: validator and API tests for
  each range; home services refuse them; defaults when absent.
- [x] 1.2 Add the order model and pricing (P4). Verify: unit tests for "Total read back", rounding edges and
  quantities.

## 2. M2: The order during the call

- [x] 2.1 Add `MenuMatcher` (P3). Verify: unit tests for exact, partial, ambiguous and missing names, and options
  within groups.
- [x] 2.2 Add the order session store and `search_menu`, `add_item`, `change_item`, `remove_item` and `review_order`
  (P3), pricing from the call's menu version. Verify: webhook tests for "Missing size", "Sold out", "Not on the
  menu", too many picks, change and remove by line, the review sentence, "Menu changes during a call", and a home
  business refusing these tools.

## 3. M3: Placing

- [x] 3.1 Add the order store, the daily number counter and `place_order` with every check (P5), and the conversation
  outcome. Verify: tests for "Changed after the read-back", `callerAgreed` false, "Too late", closed, not
  accepting, over the limits, sold out since, the caller id used, one order for a repeated tool call, concurrent
  numbers being unique, and "Two restaurants at once".
- [x] 3.2 Add the order email and the confirmation text (P6). Verify: tests for "Order placed" (email content and
  link), "Allergy noted" (highlighted), the text with and without consent, the GSM-7 and segment rules, and log
  lines without the caller's number or name.

## 4. M4: The assistant

- [x] 4.1 Add `restaurant-assistant.v1.md` and the restaurant pack's prompt (P2): facts, the compact menu with sold
  out, the cap, the "no orders" assistant, and the menu version recorded on the call. Verify: prompt tests for
  "Not accepting orders", no published menu, the cap, sold-out marking, the platform rules last, and the AI
  disclosure; the assistant request test for a restaurant (tools offered).
- [x] 4.2 Add a call-script test of a whole order call through the webhook: assistant request, a missing size, the
  add, review, place, the email, the text and the end-of-call report. Verify: it passes, and fails when the
  read-back rule is broken.

## 5. M5: Dashboard

- [x] 5.1 Add the "Phone orders" settings card, the "Order placed" outcome pill and the call page's Order card (P7).
  Verify: Vitest tests for each; the accessibility test.

## 6. M6: Documentation and verification

- [x] 6.1 Write `docs/phone-ordering.md` (how a call goes, the rules, the settings, the email and the text), update
  `docs/api.md`, measure the prompt size for the example menu and a 150-item menu, and run the full quality gate.
  Verify: all pass, and the results are recorded.
  - Recorded 2026-11-12: 1511 .NET tests (0 warnings), lint, 231 Vitest tests, the web build and its secret scan, and
    `openspec validate` pass. Prompt sizes are in `docs/phone-ordering.md` (example menu 6,105 characters; 150 items
    10,114 for the menu, about 15,200 in all).
- [x] 6.2 **Owner:** with the tunnel, give Hyderabadi House a phone number, publish its menu, and make two real order
  calls (one simple, one with a missing size and a change). Record what happened, the turn timing and any mistakes.
  Verify: the owner's results are recorded.
  - Recorded 2026-11-12 (Hyderabadi House on +1 401 684 6065, tunnel, local API; 17-item menu, 8.25% tax):
    - **Call A (52 s, info only):** asked the biryani options; the caller hung up before ordering. The assistant listed
      all four biryanis with descriptions in one 20-second answer: too long for the phone.
    - **Call B (61 s, E-101, $23.82):** 1 medium butter chicken, 2 garlic naan; read back with the right total; placed.
      Kitchen email sent. The assistant did **not** ask to confirm the callback number, the pickup time or a text
      (it placed "asap" with the caller ID, and the text was correctly not sent: no consent).
    - **Call C (139 s, E-102, $66.03):** the portion and spice level were asked; the peanut allergy was noted on both
      dishes; "make it 2 lassis" changed the line; read back word for word; number, pickup and text asked; placed.
      The email has both ALLERGY lines first; the text was written with the number, total and pickup time.
    - **Server:** every tool answered in 6–104 ms; no refusals; the caller ID was used as the callback number.
    - **Turn timing:** average 1.9–2.1 s per turn (worst 3.5 s); the model is the largest part (0.9–1.3 s).
    - **Heard as transcribed:** "Hyderabadi" came out as "Hydro Body", "dum" as "dumb"; how it sounded is the owner's
      call.
    - **Follow-ups proposed:** keep menu answers short (names only, a few at a time); make `place_order` require
      the pickup time, the callback confirmation and the text answer, so the steps cannot be skipped.
