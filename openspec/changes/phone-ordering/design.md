# Design: Phone ordering for restaurants

## Context

See proposal.md. Built on:
- **`business-types`:**
  - `IBusinessTypePack` decides the assistant and its tools;
  - `RestaurantPack` answers "not ready";
  - the conversation records the business type at the assistant request, and the dispatcher refuses tools of other
    types.
- **`restaurant-menu`:** the live menu with versions, sold-out marks per local day, and the item, group and option
  ids.
- **Home services, reused here:**
  - the tool runner: per-tool budget, at-most-once for state-changing tools by tool-call id;
  - `transfer_to_person`;
  - `NotificationService` for email kinds, and texts with consent;
  - the intake session store (a versioned per-call document).

## Goals / Non-Goals

**Goals:**
- an order that can only contain what the live menu offers, priced by the server, read back and agreed;
- a clear confirmation for the caller and a usable order email for the kitchen;
- nothing a home-services call does changes.

**Non-Goals:** the kitchen screen and statuses, delivery, payment, POS, editing placed orders.

## Decisions

### P1. Ordering settings

`BusinessProfile.Ordering` (init property, restaurants only; null means the defaults):

| Setting | Default | Range |
|---|---|---|
| `AcceptingOrders` | true | |
| `TaxRateBasisPoints` | 0 | 0–2,000 (0–20%) |
| `PrepMinutes` | 20 | 5–180 |
| `LastOrderMinutesBeforeClose` | 15 | 0–120 |
| `MaxItems` | 30 | 1–100 |
| `MaxTotalCents` | 30,000 | $10–$5,000 |

- Validated with the profile.
- Edited in Settings, section "Phone orders", restaurants only.
- An order over a limit is refused with "a large order: transfer or callback".

### P2. The restaurant assistant

**Template:** `workflows/prompts/restaurant-assistant.v1.md`, with the same placeholders style as `assistant.v1.md`:
1. **Identity:** the AI disclosure, as for home services (`SpokenGreeting`).
2. **Rules:**
   - only order what the tools accept;
   - ask every required choice;
   - never say a price or total that did not come from a tool;
   - always `review_order` and read it back word for word before `place_order`;
   - get the name, and confirm the callback number;
   - pickup only, pay at pickup;
   - when closed or not accepting, give the hours and offer `transfer_to_person`;
   - large or unusual orders (catering) go to a transfer.
3. **Facts:** hours, today's date and time, pickup only, pay at pickup, the preparation time.
4. **The menu** (compact): per category, `- Margherita pizza $12.00 (Size: Small | Medium +$3 | Large +$6;
   required)`. Sold-out items are marked "(sold out today)".
   - **Capped at 12,000 characters:** above that, only category names and item names are listed, and the tools give
     details. The size is measured in task 6.1.
5. **Preferences:** the tenant's extra instructions, quoted, as today.
6. **Platform rules, last:**
   - allergies: note them, never call a dish safe, staff will confirm;
   - medical emergency (choking, severe reaction): tell them to call 911 now and end the order.

**The pack:** `RestaurantPack.BuildPromptAsync` loads the live menu and today's sold-out set.
- **Not ready:** with no published menu, it returns the "no orders" assistant: rules 1–3, no ordering tools, only
  `transfer_to_person`.
- **Recorded on the call:** the menu version it used. The assistant request writes it on the conversation, as with
  the business type, so every tool uses that version.

The tools are listed below; with the `endCall` tool.

*Decided in task 4.1:*
- **One read:** the pack returns the prompt, the call's tools and the menu version together, from one read of the live
  menu, so the prompt and the call's prices always come from the same version.
- **The "no orders" assistant:** its own template, `restaurant-no-orders.v1.md`, so no ordering rule is ever in front
  of a model that has no ordering tools.
- **Template checks:** both restaurant templates are checked at startup like `assistant.v1.md`: their sections in
  order, each placeholder once, and the platform rules last with no placeholders.
- **The cap's fallbacks:** above 12,000 characters, descriptions are dropped first, then everything except the names,
  then the list is cut after a whole name with "(more items: use search_menu)".
- **Size measured on the example menu:** 9 items, a 1,002-character menu section and a 6,105-character prompt.

*Moved earlier (task 2.2):* the assistant request records the live menu version on the conversation already in task
2.2, and `AssistantService` reads it, because the tools need it ("Menu changes during a call"). It is recorded even
while the restaurant's assistant is not built yet.

### P3. The order session

**Storage:** `T#{t}` / `ORDERSESSION#{conversationId}`, versioned like the intake session, with a TTL of 1 day. It
holds the lines (item id, quantity, chosen option ids, note, line id `L1`, `L2`…) and `ReviewedHash`, the hash of the
lines when last reviewed.

**Matching names to the menu** (`MenuMatcher`, pure):
1. an exact name, ignoring case and punctuation;
2. then an item whose name contains all the words asked;
3. then, if exactly one, the closest by shared words.

Several equally close matches answer "which one: A or B?". Options are matched within their group the same way.

**Tools** (all restaurant-only; JSON arguments are untrusted):

| Tool | Arguments | Answer (text the assistant reads) |
|---|---|---|
| `search_menu` | `query` | Up to 5 matches with price, choices and sold-out state. |
| `add_item` | `item`, `quantity` (1–20), `choices` (names), `note` | The added line with its price and the order total so far. Otherwise what is missing or wrong: "Size is required: Small, Medium +$3.00, Large +$6.00." |
| `change_item` | `line`, and any of `quantity`, `choices`, `note` | The changed line and the total. |
| `remove_item` | `line` | The removed line and the total. |
| `review_order` | | Lines, subtotal, tax, total and the exact sentence to read back. Records `ReviewedHash`. |
| `place_order` | `name`, `phone?`, `pickup` (`asap` or `HH:mm`), `callerAgreed` (must be true), `textConfirmation` | The confirmation number, total and pickup time, or the refusal reason (design P5). State-changing, so at most once per tool-call id. |

`add_item`, `change_item` and `remove_item` change the session (version-checked, retried once on a conflict).

### P4. Prices

- **Lines:** a line is (item price + Σ chosen option changes) × quantity.
- **Subtotal:** Σ lines.
- **Tax:** `round_half_up(subtotal × rate / 10,000)`.
- **Total:** subtotal + tax.
- **Integers:** all arithmetic is in `long` cents, so there is no floating point.

Tested on the spec scenario and on rounding edges (0.5 of a cent rounds up).

### P5. Placing

**Checks, in order, each with its own spoken reason:**
1. the restaurant is accepting phone orders;
2. the cart is not empty;
3. the cart is reviewed: the hash equals `ReviewedHash`;
4. `callerAgreed` is true;
5. there is a name (the placeholder-name rules of `capture_lead`);
6. the phone number is the caller id, or the one given (as `ToolArguments.PhoneOrNull`);
7. the limits;
8. the pickup time: asap means now + `PrepMinutes`. It must fall on a time when the restaurant is open today, at or
   before closing − `LastOrderMinutesBeforeClose`, and at least `PrepMinutes` away;
9. every item is still not sold out, because it may have sold out during the call.

**The confirmation number:**
- the per-day counter `T#{t}` / `ORDERSEQ#{yyyy-MM-dd}` (local date), `ADD Next 1`, starting at 101;
- the letter is `A` + (day of year mod 26), so the numbers of yesterday and today differ;
- for example K-104, spoken as "K, one oh four".

**The order:** `T#{t}` / `ORDER#{orderId}` holds:
- a snapshot of the lines (names, options and prices at the time), the totals and the tax rate;
- the customer's name and number, the pickup time and the number;
- the menu version, the conversation id, `PlacedAtUtc` and `Status = placed`.

It has `GSI1PK = T#{t}#ORDERS` and `GSI1SK = {placedAtUtc}#{id}`, for the kitchen screen later.

**The conversation:** it gets `OrderId` and the outcome `OrderPlaced`. A new `ConversationOutcome`, so the dashboard
pill and the outcome rules are updated.

### P6. Email and text

- **`NotificationKind.OrderPlaced`:** always sent to the alert addresses for a placed order, through the existing
  claim and retry. The subject is "New phone order K-104 — pickup 6:40 PM — $42.22". The body has:
  - the items, each with its choices and notes;
  - **ALLERGY** lines first, for any note that names an allergy (matched against a fixed word list:
    allerg*, peanut, nut, gluten, dairy, egg, shellfish, sesame, soy);
  - the totals, the customer's name and full callback number, and a link to the call.

    The number is not masked (decided during task 3.2). The email goes only to the restaurant's own alert addresses,
    as every other alert does with its callback number. Staff calling the customer back is one of the mitigations
    below. The number is stored in E.164 form, and a number that is not valid is asked again, as bookings do. The
    number and name never appear in log lines.
  - A placed order always has its email and its text record, even on a call that was also escalated.
- **`NotificationKind.OrderConfirmation`:** a text to the caller, with consent as in caller-confirmations (sticky,
  STOP respected): "{Restaurant}: order K-104 confirmed, $42.22, ready about 6:40 PM. Pay at pickup. Reply STOP to
  opt out."
  - It must stay in GSM-7 within 2 segments (`ConfirmationTexts` rules).

### P7. Dashboard

- **Settings:** a "Phone orders" card for restaurants.
- **Calls and Overview:** the outcome pill "Order placed".
- **The call page:** an "Order" card: number, pickup, the lines, totals, and the allergy note.
- **Overview figures:** they treat `OrderPlaced` like Booked for "handled" counts. Orders and revenue figures come
  with `kitchen-orders`.

*Decided or found in task 5.1:*
- **The handled figure's name:** a restaurant's overview shows the "booked" figure as "Orders placed".
- **Follow-up:** a call with an order is checked for a failed kitchen email, like urgent calls, so a missed order
  is listed under follow-up.
- **Bug fixed, settings:** a settings save without `ordering` (an older page, or any home-services-style save) set it
  to null, which reset the tax rate to 0%. The stored ordering settings are now kept when a save leaves them out, and
  the page always sends them for a restaurant.
- **Bug fixed, double orders:** concurrent `place_order` calls could make two orders. An attempt that read the
  session after another's claim, but before that order was saved, claimed it again. Now a claimed session is never
  claimed again: every attempt finishes the same order id, and the store saves an id only once. An attempt cut off
  between the claim and the save is finished by the next one. A losing attempt can skip a number (C-102), but can
  never double an order.

## Risks / Trade-offs

- **[The model mishears or orders the wrong thing]** → Mitigated by:
  - every item and choice is checked by the server;
  - required choices are asked;
  - the read-back is mandatory, and placing is impossible without it for exactly this order;
  - the kitchen email lets staff call back.

  To be measured on real test calls (task 6.2).
- **[A long menu makes every turn slower and dearer]** → The compact listing is capped (P2). The tools give
  details. Latency is measured with the existing turn timing.
- **[Tax rules are more complex than one rate]** → One rate, set by the restaurant (accepted decision). The email
  and text say the total; receipts are the restaurant's.
- **[Sold out mid-call]** → Checked again when placing (P5 step 9).
- **[Prank orders]** → The caller id is stored, the restaurant sees the order before cooking, and a per-caller limit
  is a later option.

## Migration Plan

Additive. A restaurant without `Ordering` settings uses the defaults (tax 0%: the owner should set it). Home services
are unchanged. Restaurants' calls are answered only once they have a published menu.
