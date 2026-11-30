# Tasks

## 1. Build

- [x] 1.1 `PlacedOrder` change fields; `OrderingService.ChangePickupAsync` (same call, New only, once, the pickup
  checks, versioned save). Verify: integration tests for each scenario; break proofs.
  Done: 8 integration tests (changed with both notices, second change, kitchen started, impossible time x2, no
  order, same time, no consent). Break proofs: started allowed (1 failed), second change allowed (1).
- [x] 1.2 Notices: kitchen email and caller text kinds (claimed once), `ConfirmationTexts.PickupChanged`, store
  mapping, dashboard labels. Verify: unit and integration tests; break proofs.
  Done: kinds order_pickup_changed (email) and order_pickup_changed_text; 2 text tests; the order card's "Time
  changed (was ...)" with a web test; website SMS Terms and samples list the third text. Break proofs: no notices
  (3 failed), tool does not notify (3), card label (1).
- [x] 1.3 The `change_pickup` tool and its definition; prompt rules (change, name spelling, endings). Verify: tool and
  prompt tests; the full .NET and web gates.
  Done: tool, definition, wiring; prompt rules with tests. Break proof: name spell-back removed (1). Gates: 1,841 .NET
  tests (1 timing test, Storage_unavailable_during_a_safety_trigger_still_escalates(Hangs), failed under full-suite
  load and passed 3/3 alone; unrelated to ordering); web lint clean, 270 tests (SettingsPage "saves every section"
  timed out at 5 s with all workers, passed alone with and without this change and in a full run with 2 workers),
  build and secret scan passed.

## 2. Deploy

- [ ] 2.1 **AWS (owner-approved):** deploy the pilot. Verify: a test call changes a pickup time; the kitchen email
  arrives; the dashboard shows the new time.
  Progress 2026-11-30: deployed (owner-approved; function updated 23:15 UTC, /health 200; the dashboard bundle has
  "Time changed (was"; calldeckai.com SMS Terms list the pickup-change text). Remaining: the test call.
