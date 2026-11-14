# Proposal

## Why

A restaurant's phone orders reach the kitchen only by email today (phone-ordering design P6). A busy kitchen does not
watch an inbox. It needs a screen that shows new orders as they arrive, and lets staff mark progress.

This was deferred from phone-ordering (design P7, "Orders and revenue figures come with `kitchen-orders`"). It is
also the part of the product the manager will see in the demo once the pilot is hosted: call, order, and watch the
order appear on the screen.

## What Changes

- **Order statuses:** **New → Accepted → Ready → Picked up**, and **Cancelled** with a reason. The reasons are
  "caller cancelled", "item unavailable" and "other". These are owner decisions from 2026-11-13.
  - **Who:** any member of the restaurant, owner or staff.
  - **Concurrency:** each change names the order's version, so two tablets cannot overwrite each other.
  - **Logging:** each change is logged with the order number, the new status and the member, never the caller's
    name or number.
  - **Direction:** statuses only move forward. Cancelling is possible until the order is picked up.
- **"Ready" text** (owner decision):
  - when an order becomes Ready, the caller gets "Hyderabadi House: your order C-101 is ready for pickup.", but only
    if they agreed to texts on the call, with STOP respected;
  - it goes through the existing claims, consent and opt-out handling, and is sent at most once;
  - until Twilio texting is live (A2P), it is recorded as not sent, like the confirmation text today.
- **An orders API** (`/api/orders`, members of a restaurant):
  - today's orders in the restaurant's time zone, active ones first;
  - another day's orders;
  - the day's summary: the count and revenue, excluding cancelled orders;
  - the status change.

  It uses the existing `GSI1` index `T#{t}#ORDERS`.
- **The Orders page** (restaurants only):
  - **Columns** New, Accepted and Ready, with cards: number, pickup time and time left, items with choices, allergy
    notes highlighted, name and phone, and time since placed;
  - **Controls:** large touch-friendly buttons for the next step, and a Cancel with its reasons;
  - **Done list:** a collapsible "Done today" list (picked up and cancelled);
  - **Updates:** new orders appear within about 10 seconds by polling. A new order is highlighted, with an optional
    sound the person switches on;
  - **Summary:** the day's count and revenue at the top.
- **The call page's Order card** shows the order's status, and the reason when cancelled.
- **Unchanged:** the kitchen email, and the Overview's "Orders placed" figure.

## Capabilities

### New Capabilities

- `kitchen-orders`: how a restaurant's staff see and move its orders, and how a caller is told their order is ready.
  It covers:
  - the statuses and their changes;
  - concurrency;
  - the screen's freshness;
  - the day's summary;
  - the ready text.

### Modified Capabilities

None. `phone-ordering`'s requirements are unchanged: a placed order still starts as New ("placed").

## Impact

- **Domain and Application:**
  - `PlacedOrder` gains a version and its status history fields;
  - an `OrderBoardService` for the day's orders, the summary and status changes;
  - a new notification kind, `OrderReady`.
- **Infrastructure:** `DynamoOrderStore` gains a day query on `GSI1` and a versioned update.
- **API:** `OrdersApi` under `/api/orders`, with membership as everywhere. The call detail's order carries its
  status.
- **Web:**
  - the Orders page and its navigation entry (restaurants only);
  - a polling hook;
  - the sound made with the Web Audio API, so no audio file and no new dependency;
  - the call page's Order card shows the status.
- **Docs:** `docs/phone-ordering.md` (the kitchen screen) and `docs/api.md`.
- **Cost:** an open Orders page makes about 6 requests a minute. One tablet open all day is about 260,000 requests a
  month, around $0.30 in API Gateway and Lambda (cost-assumptions rates). That is acceptable for the pilot, and noted
  in the design.
- **Not in scope:** printing tickets, POS integration, payments, delivery, changing the pickup time.
