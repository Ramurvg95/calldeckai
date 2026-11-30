# Proposal

## Why

On a real test call (2026-11-30, order W-10x) the caller asked "Can I change my pickup time?" right after placing the
order. The assistant can only create a kitchen callback, so the caller left unsure, and the line went silent after
the callback answer. On the same call "Manju" was heard as "Pancho" and accepted: the name rule only asks to spell an
unusual name, and a misheard name is often a common one.

## What Changes

- A new assistant action, `change_pickup`, changes the pickup time of the order placed on the same call, while the
  kitchen has not started it, once per call. The new time passes the same checks as a new order (earliest and latest
  from the app). Otherwise the assistant offers the kitchen callback.
- The kitchen gets a "pickup time changed" email (old and new time); the caller, with text consent, a text
  ("<business> via Calldeck AI: order W-101 pickup is now 7:00 PM. ..."). The dashboard shows the change.
- Prompt: a new caller's name is spelled back once ("Is that M-A-N-J-U?"); returning callers keep their saved name.
- Prompt: after any answer, end with a question or a clear goodbye, so the line never goes silent.

## Capabilities

### New Capabilities
- `pickup-change`: changing the pickup time of an order placed on the call, and who is told.

### Modified Capabilities

## Impact

`PlacedOrder` (two optional fields), `OrderingService.ChangePickupAsync`, two notification kinds, the tool and its
definition, the restaurant prompt, the dashboard's notification labels and order card, docs, tests. Deploy:
owner-approved. A third text kind exists for the 10DLC campaign samples (texts are off until approval).

## Out of scope

- Changing items, or orders from an earlier call (the kitchen callback stays the way).
- More than one change per call.
