# Tasks

Each task leaves `dotnet build` (0 warnings), `dotnet test` and the web gate green; break proofs for each behaviour.

- [x] 1.1 `OrderingWindow` and `OrderingSettings.AcceptOrdersAhead`: open / opens later today / closed for today with
  the next opening (split days, closed days, the last-order margin, orders switched off). Verify: unit tests for each
  scenario, including two intervals a day and a week with closed days; break proofs.
  - *2026-11-17, done:* 13 unit tests (the manager's hours: before opening, open at both edges, after the last order,
    a closed Sunday, lunch and dinner, switched off, no hours, an interval shorter than the margin, orders ahead, the
    call-start words). Break proofs, each caught: margin ignored, ahead ignoring the setting, no next day, the latest
    opening instead of the earliest, switched off ignored.
- [x] 1.2 Use it: `add_item` refuses while closed (`ordering_closed` with the words), `PickupTime` and `place_order`
  follow it (ahead on: earliest is opening plus preparation; off: nothing while closed), the restaurant prompt states
  the status, the template rules say to tell callers before taking items and never to substitute, and `not_on_menu`
  says to ask. Verify: unit and integration tests for every spec scenario; prompt tests for the status lines; break
  proofs.
  - *2026-11-17, done:* integration tests through the webhook: before opening (no items, "open today at 6:30 PM"),
    after the last order (no items, next opening), closing during a call (place refused), orders ahead (asap = opening
    plus preparation; a time before that refused), ahead off with a later time (refused); `not_on_menu` wording; the
    prompt's status lines and rules. The tests' clock became settable for "time passes during a call". Break proofs,
    each caught: add_item and place_order without the check, ahead counted from now, no status in the prompt, the
    no-substitute rule removed, `not_on_menu` without "add nothing". Real run: the local API's assistant for Hyderabad
    House (open all day locally) says "Phone orders are OPEN right now. The last phone order today is taken at 11:44
    PM." and carries both rules.
- [x] 1.3 The setting in Settings (a checkbox under phone orders, saved and shown). Verify: Vitest tests; the
  accessibility test; break proofs.
  - *2026-11-17, done:* the checkbox under "Take orders by phone" with its explanation, disabled while phone orders
    are off; saved; older settings read and sent as off. Vitest 47 (settings and accessibility). Break proofs, each
    caught: not sent, not disabled, older settings sent without the field (that test was strengthened after the
    first break was missed). Gate: dotnet build 0 warnings, 1,657 tests; web 265 twice; build clean.
- [ ] 2.1 **AWS (owner-approved):** deploy; real calls on the pilot while closed (orders ahead off, then on) and while
  open. Verify, recorded here: what the assistant said and that only the right orders were placed.
