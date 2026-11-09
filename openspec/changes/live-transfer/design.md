# Design: Live transfer to a person

## Context

See proposal.md. Tool calls already run in `VapiToolDispatcher` with a 4 s budget, once per `toolCallId` for
state-changing tools; the life-safety path ends the call. Real Vapi payloads (design D2 of the MVP) carry
`message.call.monitor.controlUrl` and `listenUrl`, which we deliberately never log or store, because they control a live
call.

## Goals / Non-Goals

**Goals:** a transfer decided entirely by backend rules; a callback lead that survives a missed transfer; at most one
transfer per call.

**Non-Goals:** routing among several people; warm transfers (later).

## Decisions

### X1. Our own tool plus Vapi's live call control, not Vapi's `transferCall`

**Verified 2026-11-09** (docs.vapi.ai/calls/call-dynamic-transfers): for a destination chosen at call time, a function
tool reaches our server "with `message.call.monitor.controlUrl`", and the server executes the transfer by POSTing to
that URL a body of the form `{ "type": "transfer", "destination": { "type": "number", "number": "+1555555555" },
"content": "Transferring you to support now." }` (E.164 numbers; `"type": "sip"` with `sipUri` for SIP).

So `transfer_to_person` is a normal function tool in our dispatcher: the backend checks the rules (X2), stores the lead
(X3), then POSTs the transfer to the control URL. The model never sees or chooses the number.

*Alternatives:* Vapi's built-in `transferCall` tool with a fixed destination (the model would decide when to transfer,
and our rules would not run); the `transferCall` tool without destinations, which makes Vapi send a
`transfer-destination-request` to our server (docs.vapi.ai/call-forwarding, checked 2026-11-09). That would also work,
but nothing plays to the caller while Vapi waits, and its response shape for declining is not documented on the pages
checked. Kept as a fallback if the control-URL route proves unreliable.

### X2. The rules

In order, the first that fails decides: safety escalation (answer: the escalation script); a transfer already
attempted for this call; no transfer number on the profile; outside transfer hours (the profile's `TransferHours`, or
its opening hours) in the business's time zone. All are pure checks on stored data, testable offline.

### X3. Lead and alert first, then the transfer

Before POSTing the transfer, the tool stores a callback lead ("transfer requested", caller ID as the number, intake
summary if any) and triggers the business's urgent alert of kind `transfer_requested` (`urgent-lead-notifications`). If
the transfer is not answered, the business still has the lead and the email.

### X4. At most once

The tool is state-changing (`IToolResultStore`); in addition the call's transfer attempt is claimed on the conversation
record, so a second, different tool call in the same call is refused ("already attempted").

### X5. Control URL handling

The control URL is read from the tool-calls message (`message.call.monitor.controlUrl`, a new field in the typed
message), used once, never logged or stored. The POST has a 1.5 s timeout; failure → error result suggesting a
callback (the lead already exists). Because the URL comes from the request body, it is only called if it is HTTPS on the voice platform's host
(`Vapi:ControlUrlHostSuffix`, default `vapi.ai`), so a forged body cannot make the API post elsewhere (added during
implementation, task 2.2). It is a method on the typed message, not a property, so the record's `ToString` never prints
it.

### X6. Free Vapi number and outbound legs

**Verified 2026-11-09** (docs.vapi.ai/phone-calling): "Outbound calls aren't supported on free Vapi numbers." The
transfer page lists behaviour for "Vapi numbers", including a no-answer ended reason `call.forwarding.no-answer`.
Whether a transfer works on our free number is **unverified**; task 4.2 tests it on a real call. If it does not, the
owner decides on importing a number (the manager's Twilio account), and the design is unchanged apart from the number.

## Risks / Trade-offs

- **[Blind transfers that are not answered end the call]** → The lead and the email exist before the transfer; the
  dashboard shows the transfer as not completed.
- **[Hours are not presence]** → Within hours, nobody may pick up; same mitigation. Presence or on-call rotation is a
  later change.
- **[Control URLs are powerful]** → Read once from the authenticated webhook, never logged or stored; the sanitizer and
  the PII check already treat them as secrets.

## Migration Plan

Additive. Without a transfer number, `transfer_to_person` always offers a callback. Rollback: remove the number.

## Open Questions

- Warm transfer with a summary for the person (after blind transfer is proven).
