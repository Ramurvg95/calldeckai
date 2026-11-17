# Tasks

Each task leaves `dotnet build` (0 warnings), `dotnet test` and the web gate green. No new dependency. Each
behaviour's test is shown to fail with the code broken on purpose, then the code restored. Nothing in AWS.

## 1. Statuses and the store

- [x] 1.1 Add the statuses (K1): `OrderStatuses` (`CanMove`, the reasons), `PlacedOrder`'s version, step times and
  cancel reason, read with defaults for old orders. Verify: unit tests for every allowed and refused move, the
  reasons, and an old order's JSON read as version 1, status placed; break proofs.
- [x] 1.2 Add the day query and the versioned update to `DynamoOrderStore` (K2). Verify: integration tests: a day's
  orders in order, another tenant's never included, the day's edges, a versioned update, a stale version refused, an
  old order (no `Version`) updated from 1; break proofs.

## 2. The service and the API

- [x] 2.1 Add `OrderBoardService` and `/api/orders` (K3): the day's orders and summary in the restaurant's time zone,
  status changes with the version and the reason, logging, members only, home services 404. Verify: integration
  tests for the scenarios "Another restaurant", "Two tablets at once", "Cancelled", "A step skipped" and "A day with
  a cancellation"; owner and staff can both change; logs without name or phone; break proofs.
- [x] 2.2 Add the ready text (K4): `NotificationKind.OrderReady`, its wording, consent and recipient, and the send
  after a change to `ready`. Verify: the scenarios "Agreed to texts" (once, even when marked Ready on two tablets)
  and "Did not agree" (no consent recorded); GSM-7 and 2 segments; a send failure does not fail the change; break
  proofs.

## 3. The Orders page

- [x] 3.1 Add the Orders page (K5, K6, K7): the columns and cards, the next-step and cancel buttons, the inline Ready
  confirmation when a text would go, "Done today", the summary, the navigation entry for restaurants, polling every
  10 s (paused when hidden), the new highlight and the optional sound. Verify: Vitest tests for each (fake timers
  for polling, a fake audio context), a 409 shown as "Updated on another screen", home services without the entry;
  the accessibility test; break proofs.
- [ ] 3.2 Show the status, and the reason when cancelled, on the call page's Order card. Verify: Vitest tests; the
  call detail API test carries the status.

## 4. Docs, gate and a real run

- [ ] 4.1 Update `docs/phone-ordering.md` (the kitchen screen, the statuses, the ready text) and `docs/api.md`, and
  run the full gate. Run it for real locally: place an order through the webhook, see it appear on the Orders page
  in the browser within about 10 seconds, move it to Ready (the text written to the outbox folder), then Picked up.
  Verify: results recorded here.
- [ ] 4.2 **Owner:** in the demo, on the hosted pilot, call, order, and watch the order appear on the Orders page,
  then mark it ready. Verify, recorded here: the time from "placed" to appearing, and anything the kitchen view
  needs.
  - *2026-11-16, on the hosted pilot:* order I-101 from a real call was moved New -> Accepted -> Ready -> Picked up on
    the hosted Orders page (version 4). The owner first had to join the business by invitation: the platform admin is
    not a member (by design). Still open: the time from "placed" to appearing, and the kitchen's feedback.
