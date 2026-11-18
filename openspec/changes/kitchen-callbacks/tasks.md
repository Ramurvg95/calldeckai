# Tasks

Each task leaves `dotnet build` (0 warnings), `dotnet test` and the web gate green, with break proofs.

- [x] 1.1 `CallbackTask` and its store: create once per call and reason, today's list (open first), done with a
  version, kept 30 days. Verify: integration tests (once per call and reason, another tenant never seen, a stale done
  refused); break proofs.
- [x] 1.2 Automatic tasks at the end of a restaurant call (items but no order; a person asked for and not reached),
  with the email. Verify: integration tests for both scenarios, a placed order makes none, a repeated report makes one;
  break proofs.
- [x] 1.3 The tools `request_callback` and `order_status`, in the restaurant tool set and prompt. Verify: integration
  tests through the webhook (the spec scenarios, another number gets nothing); prompt tests; break proofs.
- [x] 2.1 `/api/callbacks` (today, done). Verify: integration tests (members only, home services 404, two tablets).
- [x] 3.1 The Orders page "Call back" section (Call, Copy, Done, the new highlight and sound), and Call links on order
  cards and the call page. Verify: Vitest tests; the accessibility test; break proofs.
  - *2026-11-18, 1.1–3.1 done:* integration tests through the webhook and the dashboard API: an unfinished order makes
    one task (a repeated report none, emailed once), a placed order none, a person not reached one; `request_callback`
    (a repeat makes none, an unknown reason is stored as `other`); `order_status` for the calling number only; another
    restaurant never sees a task; done once, a second screen 409, four screens at the same moment one 200. Vitest: the
    section, Call links (`tel:`), Done, 409, the new highlight and sound; accessibility. Break proofs, each caught
    (13); one proof showed the service's version check is redundant with the store's (the store's condition is the
    guard that matters), so a same-moment test was added and the store's condition proved. Gate: 1,717 .NET tests, 0
    warnings; web 268 twice; build clean. Docs: phone-ordering.md and api.md.
- [ ] 4.1 Docs and a full gate; **AWS (owner-approved):** deploy and real calls: an unfinished order, "add a naan to my
  order", "is my order ready?". Verify, recorded here.
