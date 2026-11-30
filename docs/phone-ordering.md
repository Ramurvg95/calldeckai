# Phone ordering

How a restaurant's assistant takes pickup orders by phone (change `phone-ordering`). The menu it orders from is set up
as in [restaurant-menu.md](restaurant-menu.md).

**In short:** the caller orders, the assistant reads the order back with the total, the caller agrees, and the order
gets a number such as C-101. The kitchen is emailed and the caller can get a text. Orders are for **pickup only** and
are **paid at pickup**: no delivery, and no payment over the phone.

## How a call goes

1. **The call starts.** The assistant gets the menu version live at that moment, with today's sold-out items marked.
   The whole call orders from that version, even if a new one is published during the call.
2. **The caller orders.** For each dish the assistant calls `add_item`. The server finds the dish by name, checks it
   is on the menu, available now and not sold out, and asks for any required choice ("Portion is required: Single,
   Family +$12.00"). A dish not on the menu is refused, with similar dishes offered. Asked what there is, the
   assistant names at most four dishes with their prices, then offers more (`search_menu` returns four and says how
   many more match).
3. **Changes.** `change_item` and `remove_item` work on a line (L1, L2…).
4. **The read-back.** `review_order` returns the whole order with its subtotal, tax and total. The assistant reads it
   word for word and asks if it is right. Every price comes from the server; the assistant never adds up. The answer
   also lists the questions that come next.
5. **The questions.** Once the caller agrees, the assistant asks, one at a time and waiting for each answer: the
   name, whether the number they are calling from is the best callback number, when they will pick it up (as soon as
   possible or a time today), and whether they would like a text.
6. **Placing.** With the caller's yes and their answers, `place_order` places the order once. It answers with the
   number, the total and the pickup time, which the assistant tells the caller.
7. **After placing.** The kitchen email and the caller's text are sent at once, and the call is stored as
   **Order placed**.

A caller can ask for a person at any time: `transfer_to_person`, as for every business ([live-transfer.md](live-transfer.md)).

## The rules the server keeps

The prompt asks the assistant to follow these rules; the server enforces them, whatever the assistant does.

| Rule | What happens |
|---|---|
| **Only menu items** | Not on the menu, not available, outside its hours, or sold out: refused, with alternatives. |
| **Required choices** | Asked for; nothing is added without them. |
| **Server prices** | Item price plus choice prices, in whole cents. Tax is the restaurant's rate on the subtotal, rounded half up to the cent. |
| **Read back before placing** | Placing is refused before `review_order`, and again after any change since. |
| **The caller agreed** | `callerAgreed` must be true. |
| **The caller's answers** | Never assumed (found on a real call, 2026-11-12): the pickup time (`pickup`), the callback number (`callbackConfirmed: true` for the calling number, or another `phone`) and a text (`textConfirmation` true or false). Any missing: refused with `missing_answers`, naming all of them at once. |
| **Name and callback number** | Both are needed. The number is stored in full form (+12175550142); one that is not a valid number is asked again. |
| **Pickup time** | "As soon as possible" is now plus the preparation time, rounded up to 5 minutes. A requested time is rounded up to 5 minutes too (9:33 PM becomes 9:35 PM), and the assistant says it exactly as given. It must be today, at least the preparation time away, and within opening hours. Orders stop the "last orders" minutes before closing. |
| **Limits** | More items or a higher total than the restaurant allows: offered a transfer instead. |
| **Sold out during the call** | Checked again when placing: the caller is told, and nothing is placed. |
| **One order per call** | Placing again, or several attempts at once, return the same order. An attempt cut off mid-way is finished by the next one. A number may be skipped (C-102), but an order is never doubled. |

**Confirmation numbers:** a letter for the day and a count from 101, per restaurant: C-101, C-102… The letter changes
every day (A to Z by day of the year), so today's C-101 is not confused with yesterday's.

## Settings

Owners set these in **Settings → Phone orders** (restaurants only):

| Setting | Default | Range |
|---|---|---|
| **Take orders by phone** | On | When off, the assistant takes no orders: it gives the opening hours and offers a transfer. |
| **Tax rate** | 0% | 0% to 20%, one rate for the whole menu. |
| **Preparation time** | 20 minutes | 5 to 180. |
| **Last orders** | 15 minutes before closing | 0 to 120. |
| **Largest order** | 30 items | 1 to 100. |
| **Largest order total** | $300 | $10 to $5,000, before tax. |

With **no published menu**, the assistant also takes no orders. The opening hours, the alert addresses and the transfer
number are the shared settings.

## The kitchen email

Sent to the restaurant's alert addresses for every placed order:

```
Subject: New phone order C-101 — pickup 6:20 PM — $61.16

ALLERGY: Mango lassi: "peanut allergy"
The assistant did not say any dish is safe. Check with the customer before cooking.

Order C-101, pickup at 6:20 PM (Tue Nov 10). Payment at pickup.

2 x Chicken biryani (Family, Hot)  $52.00
1 x Mango lassi  $4.50
    Note: peanut allergy

Subtotal: $56.50
Tax (8.25%): $4.66
Total: $61.16

Name: Priya
Callback number: +12175550142

Open the call: https://…/conversations/…
```

- **Allergy notes come first.** A note is treated as an allergy when it has a word starting "allerg", or names peanut,
  nut, gluten, dairy, egg, shellfish, sesame or soy (whole words: "nutmeg" and "eggplant" are not).
- **Never called safe.** The assistant never says a dish is safe for an allergy, whatever its tags say. It says the
  kitchen will see the note and the staff will confirm.
- **Not sent:** a failed email is retried at the call's next event. If it still fails, the call is listed under
  follow-up on the overview.

## The caller's text

Only if the caller said yes when asked. The opt-out (STOP) is kept, as for booking texts
([caller-confirmations.md](caller-confirmations.md)):

```
Hyderabadi House via Calldeck AI: order C-101 confirmed, $61.16, ready about 6:20 PM. Pay at pickup. Questions? Call +1 217 555 0100. Reply STOP to opt out.
```

It is plain GSM-7 within 2 text segments. A very long restaurant name is shortened, never the number, total or time.

## On the dashboard

- **Calls:** the outcome **Order placed**, with a filter for it.
- **The call page:** an **Order** card with the number, the pickup time, the lines, the totals and the payment. Allergy
  notes are highlighted.
- **Overview:** a restaurant's handled figure is **Orders placed**.

## Calling callers back (kitchen-callbacks)

- **Call from the screen:** every number on the Orders page and the call page is a **Call** link (`tel:`, dials on a
  phone) with **Copy** (for a tablet or computer without a line). The kitchen calls from its own phone, so the caller
  sees the restaurant's number.
- **Call back** tasks sit at the top of the Orders page, highlighted with the new-order sound, and are emailed to the
  alert inbox:
  - **Order not finished:** a call took items but placed no order; the note lists the items.
  - **Asked for a person:** the transfer was refused, failed or not answered, and no order was placed.
  - **Change to an order / Cancel an order / Call back:** the assistant's `request_callback`, with a short note and the
    order number. The assistant says the kitchen will call back and never says the change is made.
  - One task per call and reason; **Done** names the version the screen showed, so two tablets cannot both mark it.
    Kept 30 days.
- **"Can I change my pickup time?"** (pickup-change) On the same call, the assistant's `change_pickup` moves the order
  placed on that call to a new time, once, while the order is New, after the same checks as a new pickup. The kitchen
  gets a "Pickup time changed: order C-101 now 7:00 PM (was 6:20 PM)" email, the order card shows "Time changed (was
  6:20 PM)", and a caller who agreed to texts gets "<restaurant> via Calldeck AI: order C-101 pickup is now 7:00 PM."
  Anything else (a second change, an accepted order, an order from another call) goes to `request_callback`.
- **"Is my order ready?"** The assistant's `order_status` gives today's orders placed from or for the calling number
  only: number, status (received, being prepared, ready, picked up, cancelled) and pickup time.

## Understanding callers (call-quality)

- A dish is found from its name and its choices ("mango lassi" is Lassi, Mango), and choices said with it count.
- Pickup "in 30 minutes", "half an hour" or "in an hour" is understood; a time that is not possible is refused with the
  earliest real time.
- A returning caller is asked "Is this order for Manju again?" (the name of their last order at this restaurant, by
  the number they call from, kept a year).
- Restaurant calls listen for the restaurant's own menu words (at most 50).
- Dishes tagged `house favourite` are suggested first; the assistant never calls a dish popular otherwise.

## The prompt and its size

The templates are `workflows/prompts/restaurant-assistant.v1.md` and, for no orders, `restaurant-no-orders.v1.md`. Both
are checked at startup: their sections are in order, each placeholder appears once, and the platform rules
(allergies, emergencies, no payment details) come last with nothing from the restaurant after them.

The menu listing is capped at 12,000 characters. Above that, descriptions are left out first, then everything but the
names, and the assistant uses `search_menu` for the details. Measured on 2026-11-12:

| Menu | Menu listing | Whole prompt |
|---|---|---|
| The example menu (`web/public/menu-example.csv`, 9 items) | 1,002 characters, with descriptions | 6,105 characters |
| A realistic 150-item menu (10 categories, a description each, most with a size, some with a spice level) | 18,124 with descriptions, so 10,114 without: every price and choice kept | about 15,200 characters (about 3,800 tokens) |

## Logs

The order email and text are logged by kind, call id, tenant and outcome, never with the caller's name or number.

## Not in this change

- **Delivery**, **paying by phone** and **orders for another day**.
- **A kitchen screen** with "accepted" and "ready": the planned `kitchen-orders` change. Until then, the kitchen works
  from the email.
- **Real texts** need the Twilio number's A2P 10DLC registration. Until then, the demo writes texts to a folder.
