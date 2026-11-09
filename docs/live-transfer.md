# Transfer to a person

When a caller asks for a person, the assistant calls the `transfer_to_person` tool and the **backend** decides whether
the call can be connected now. If it can, the backend tells Vapi to transfer the call to the business's transfer number.
If not, the assistant says nobody can take the call right now and offers a callback. Design:
`openspec/changes/live-transfer/design.md`.

All commands are bash, in WSL, from the repository root (`~/src/dispatch-ai`).

## 1. What decides a transfer

In this order, the first rule that fails decides:

1. **Safety first:** a call escalated for safety is never transferred. The caller hears the safety script again.
2. **Once per call:** a second transfer request in the same call is refused, also if Vapi delivers it twice.
3. **A transfer number** must be set on the profile.
4. **Hours:** it must be within the transfer hours in the business's time zone. Without transfer hours, the opening
   hours apply.

The destination is always the profile's number. The model cannot choose or change it: the tool has no number
parameter, and anything in its arguments is ignored.

Before the transfer, the backend stores a **callback lead** ("Caller asked to speak to a person (transfer
requested).", the caller ID as the number) and emails the business a **transfer alert**
([notifications.md](notifications.md)). If nobody answers, the business still has the request.

The call page in the dashboard shows "Asked for a person" with the outcome:

- transferred;
- not answered: call the customer back;
- could not be made: call the customer back;
- refused, with the reason, for example outside hours.

## 2. Settings

On the profile (seed file, then `dotnet run --project src/DispatchAi.Api -- seed`):

```json
"transferNumber": "+12175550199",
"transferHours": [ { "day": "Monday", "opens": "09:00:00", "closes": "16:00:00" } ]
```

- `transferNumber`: E.164. No number: every request is answered with a callback offer.
- `transferHours`: optional. Leave it out to use the opening hours; `[]` means never.
- The demo seed has the fictional `+12175550199` (the repository is public). For a real test, put your own number in
  a **local** copy of the seed file (`seed/*.local.json` is git-ignored) and seed from it:
  `dotnet run --project src/DispatchAi.Api -- seed seed/my-tenant.local.json`. Never commit a real phone number.

API settings:

| Setting | Meaning | Default |
|---|---|---|
| `Vapi:ControlUrlHostSuffix` | Only HTTPS control URLs on this host or its subdomains are ever called. The URL comes from the webhook body, so this stops a forged body from making the API post elsewhere. | `vapi.ai` |
| `Vapi:TransferTimeoutMilliseconds` | How long Vapi may take to accept the transfer; after that, the assistant offers a callback | `1500` |

## 3. Try it locally (no phone call)

1. DynamoDB Local, the table and the demo business: [local-development.md](local-development.md), section 4.
2. Start the API: `dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099`.
3. Send one `transfer_to_person` tool call to the webhook, built from the recorded fixture
   `tests/DispatchAi.IntegrationTests/Fixtures/vapi/tool-call-and-end-call/0003-tool-calls.json` with `toolCallList`
   replaced, and the `X-Vapi-Secret` header from your User Secrets (as in [notifications.md](notifications.md),
   section 3).

During the demo business's opening hours (Monday to Friday 8–17, Saturday 9–13, Chicago time) the API logs:

```text
Notification TransferRequested on call <id> for tenant demo-main-street: Sent (1 address(es)).
Transfer on call <call id>: failed no_control_url.
```

The rules passed, and the lead and the alert (in `src/DispatchAi.Api/outbox/`) were created. The transfer itself was
not attempted: the fixture's control URL is a sanitised placeholder, not a Vapi host. The tool answered with the
callback error. Outside the opening hours the log says `refused outside_hours` instead. Verified 2026-11-09 at 10:56
Chicago time; the API answered in 92 ms.

## 4. Real-call test (task 4.2, owner and Claude)

The only way to see a real transfer. Costs a few minutes of Vapi time plus the transferred leg.

1. Set your own phone as `transferNumber` in a local seed file (section 2) and seed it. The time must be within
   transfer hours.
2. Start the tunnel and the API as for any live call ([local-development.md](local-development.md), section 7).
3. Call the demo number from a **different** phone, and say: "Can I speak to a person, please?"
4. Expect: "Connecting you now. Please hold." Then your phone rings.
5. Answer it once, and hang up. Then repeat and leave it unanswered.
6. Record in [manual-e2e-test.md](manual-e2e-test.md), under "Findings from test calls":
   - whether the free Vapi number can transfer at all;
   - the ended reason in the Vapi call log for the answered and unanswered transfer;
   - what the dashboard showed;
   - the cost of both legs.

**If the free number cannot transfer**, stop: whether to import a number (the manager's Twilio account, a monthly cost)
is the owner's decision. Vapi documents that "Outbound calls aren't supported on free Vapi numbers"; whether a transfer
counts as one is **unverified**.

## 5. Limits

- **Answered or not:** Vapi reports `call.forwarding.no-answer` and `call.forwarding.operator-busy` only when its
  transfer outcome detection is on. Otherwise a transfer ends as `assistant-forwarded-call`, which does not say whether
  anyone answered. The dashboard then shows "Transferred", and the lead and the alert are the safety net. How to turn
  detection on is to be checked with task 4.2.
- **Hours, not presence:** within the transfer hours nobody may be free to answer. Presence and on-call rotations are a
  later change.
- **Blind transfer only:** the person answering gets no summary. They can open the call in the dashboard from the
  alert email. Warm transfers come later.
