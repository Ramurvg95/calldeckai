# Design

## Context

See proposal.md for why. From the code today:

- **The order:** `PlacedOrder` (Domain) has `Status = "placed"` and no version. `DynamoOrderStore` saves it once at
  `T#{t}` / `ORDER#{id}`, with the JSON in `Data`, and indexes it on `GSI1` as `T#{t}#ORDERS` /
  `{placedAtUtc ISO}#{id}`. That index was added for this screen and is not read yet.
- **Notifications** are one record per call and kind, claimed before sending. `CallAlerts.Expected(facts)` decides the
  kinds from the call's facts, and `CallNotifier` reads the facts fresh (the order included, since phone-ordering
  3.2). The order's text consent is `PlacedOrder.TextConsent`.
- **Dashboard routes** use `TenantMembershipFilter`: membership decides the tenant, and owners and staff are both
  members. Restaurant-only pages are shown by `businessType` (the Menu page does this).
- **The web app** has no polling yet. Pages load once and on demand.

## Goals / Non-Goals

**Goals:**
- A screen a kitchen can leave open on a tablet: it is fresh within about 10 seconds, readable at arm's length, and
  touch-friendly.
- Status changes that two tablets cannot corrupt, and a ready text sent at most once.

**Non-Goals:**
- Push updates (WebSockets or server-sent events): the pilot is Lambda behind an HTTP API, and polling is enough.
- Undoing a step. Statuses only move forward; a wrong order is cancelled. See Risks.
- Printing, POS, payments, delivery, changing the pickup time.

## Decisions

### K1. The status on the order, with a version

- **Statuses:** `placed` (shown as New), `accepted`, `ready`, `picked_up` and `cancelled`.
- **New fields on `PlacedOrder`:**
  - `Version`, starting at 1; orders saved before this change read as 1;
  - the time of each step: `AcceptedAtUtc`, `ReadyAtUtc`, `PickedUpAtUtc`, `CancelledAtUtc`;
  - `CancelReason`: `caller_cancelled`, `item_unavailable` or `other`.
- **The rules live in one place:** `OrderStatuses.CanMove(from, to)` in the Domain:
  - the next step only;
  - `cancelled` from any status but `picked_up` and `cancelled`.
- *Alternative considered:* a separate status item per order. That means two writes per change and two reads per
  card, for no benefit at this size.

### K2. The store: the day by GSI1, versioned updates

- **`ListAsync(fromUtc, toUtc)`:** one query on `GSI1`, with the sort key between `fromUtc ISO` and `toUtc ISO + "~"`.
  It reads every page; a restaurant's day is a few hundred orders at most.
- **`UpdateAsync(order, expectedVersion)`:** a `PutItem` with the next version and the condition `Version =
  :expected`. It also accepts the case where `Version` does not exist yet and `:expected` is 1, for orders saved
  before this change. A lost race returns false. The `GSI1` keys are kept unchanged.

### K3. The API

| Endpoint | What |
|---|---|
| `GET /api/orders?date=yyyy-MM-dd` | That local day, or today if no date: `{ date, timeZone, summary: { orders, revenueCents }, orders: [...] }`, newest first. Each order has its status, version, step times, lines with `allergy`, totals, name, phone and `conversationId`. |
| `POST /api/orders/{id}/status` | `{ status, version, reason? }`. `200` with the order; `409` with `{ current }` if outdated; `400` if the move is not allowed or the reason is missing or unknown; `404` if no such order in this restaurant. |

- **Who:** members only, through `TenantMembershipFilter`. A home-services business gets `404`.
- **Day boundaries:** in the restaurant's time zone.
- **Logging:** `Order {Number} for tenant {t}: {from} → {to} by {userId}`. There is no name or phone, and the user id
  is logged as it is for settings saves.

### K4. The ready text

- **A new kind, `NotificationKind.OrderReady`,** a text. `CallAlerts.Expected` adds it when the order's status is
  `ready` or `picked_up`, so a retry at a later event still sends it once. `HasTextConsent` and `TextRecipient` use
  the order, as `OrderConfirmation` does.
- **The wording:** `ConfirmationTexts.OrderReady`: "{Restaurant}: your order {number} is ready for pickup.{Questions}
  Reply STOP to opt out." It is GSM-7 and at most 2 segments, under the same rules as the other texts.
- **Sending:** after a successful change to `ready`, the service calls `CallNotifier.NotifyAsync(conversationId, …)`
  with the restaurant's own number for the "Questions? Call …" line, when one is assigned. The claim makes it
  at-most-once. A failure is recorded and retried at the next event, and never fails the status change.
- *Built in task 2.2:*
  - **Only the ready text:** the send goes through `CallNotifier.NotifyOneAsync(conversationId, OrderReady)`. The
    first version used the call's full alert pass, and a test showed that it also sent a confirmation the call still
    owed, late, at the moment of the ready tap.
  - **No "Questions? Call" line for now:** the restaurant's own number is not known outside a call. The tenant's
    data does not hold it yet; the Overview's `businessNumber` has the same gap.

### K5. Polling, the new-order highlight and the sound

- **Polling:** `useOrders` polls `GET /api/orders` every 10 seconds while the page is visible, pauses when the tab is
  hidden, and refreshes at once when it comes back.
- **Cost:** about 6 requests a minute per open screen. One tablet open all day is about 260,000 requests a month,
  around $0.30.
- **"New":** an order not seen in the previous answer is new. The first answer marks nothing new. A new order is
  highlighted for 60 seconds.
- **The sound:** a short two-tone beep made with the Web Audio API (no file). It is off by default. Browsers allow
  audio only after a gesture, so the **Sound on** button both turns it on and unlocks audio. The choice is remembered
  in `localStorage` for that device.

### K6. A Ready that texts asks first

Marking Ready can text the customer, and a text cannot be taken back. When the order's caller agreed to texts, the
Ready button asks inline: "Mark ready and text the customer?" with **Yes** and **No**. Without consent it changes at
once. Cancel always asks for its reason.

### K7. The page

- **Layout:** three columns (New, Accepted, Ready) on a wide screen, and stacked on a narrow one.
- **Cards:**
  - the number is large;
  - the pickup time shows as "in 12 min" or "late 3 min";
  - the lines, with allergy notes in the red box used on the call page;
  - the name and phone;
  - "placed 4 min ago".
- **Below:** "Done today" (picked up and cancelled) is collapsible.
- **At the top:** the summary.
- **Navigation:** the Orders entry is for restaurants only, like Menu.
- **On a 409:** the card reloads and says "Updated on another screen".

## Risks / Trade-offs

- **[A mis-tap moves an order a step]** Forward-only means a wrong Accepted or Ready cannot be undone. → Two
  mitigations:
  - the step that has a consequence outside the kitchen (Ready with a text) asks first (K6);
  - otherwise the kitchen carries on, as the next step is usually right anyway.

  Undo can be added later if real use asks for it.
- **[Polling delay]** Up to about 10 seconds plus the request time. → It is enough for a kitchen. Push is a later
  change on measured need.
- **[A tablet left open forever]** → The cost is small (K5). A session that expires shows the sign-in page, as
  everywhere.
- **[Day boundaries]** An order placed just before midnight belongs to the previous day. → Pickup is the same day
  (phone-ordering), so this is rare and correct.

## Migration Plan

- **Existing orders** read as version 1 with status `placed`. No data migration.
- **Rollback:** revert. The new fields are ignored by the old code, because the JSON is read with defaults.
