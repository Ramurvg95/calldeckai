# Proposal: kitchen-callbacks

## Why

A restaurant needs to reach callers (an item ran out, an order is late, something is unclear), and callers call back
("is my order ready?", "add a naan"). Today the Orders page shows the number as plain text, nothing tracks who needs a
call, and calls the assistant could not finish are lost: on 2026-11-17 a caller's order (Chicken Madras, Garlic Naan,
a pakoda) ended unplaced over an unclear pickup time, and nobody knew.

## What Changes

- **Calling from the screen:** the number on each order card, callback task and call page is a **Call** link
  (`tel:`) with **Copy**, so a phone dials it and a tablet shows it to dial.
- **Callback tasks** for restaurants, shown at the top of the Orders page with the new-order highlight and sound:
  - created **automatically** at the end of a call that took items but placed no order ("order not finished", with
    the items), or that asked for a person nobody could take;
  - created **by the assistant** (`request_callback`) when a caller wants to change or cancel an order, or needs
    something only staff can do; the assistant says the kitchen will call back and never promises a change;
  - each with the name, number, reason, a short note, the order number if any, a link to the call, **Call** and
    **Done** (versioned, so two tablets cannot both mark it, and nobody calls twice);
  - one per call and reason; an email to the restaurant's alert inbox for each new task.
- **Order status by phone** (`order_status`): a caller asking about their order hears today's orders for the number
  they call from: number, status (being prepared, ready) and pickup time. Never another number's orders.

## Not in this change

- Texts from the order card (after Twilio A2P), two-way texts, the assistant changing or cancelling an order itself
  (a later setting), calling through the platform's number.

## Impact

- Domain/Application: `CallbackTask`, its store and service; end-of-call hook; two restaurant tools; prompt rules.
- API: `/api/callbacks` (list, done). Notifications: a `callback_requested` email. Web: Orders page section, call links.
- Data: `T#{t}` / `CALLBACK#{id}` indexed by day; kept 30 days.
