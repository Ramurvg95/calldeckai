# Proposal: Phone ordering for restaurants

## Why

The owner's goal for restaurants (2026-11-11):
- the receptionist answers the restaurant's phone and takes an order **from its menu**;
- it confirms the amount to pay and gives a confirmation number, with a text if the caller wants one;
- it transfers to a person in the restaurant when asked.

The previous changes built the foundation: business types (a restaurant has its own pack), and the menu (draft,
publish, sold out). A restaurant's calls are declined today ("not available"), because its pack has no assistant.
This change gives it one.

Decisions taken (business-types proposal, 2026-11-11): pickup only, pay at pickup, one tax rate per restaurant.

## What Changes

- **Ordering settings** for restaurants, in Settings, section "Phone orders":
  - accepting phone orders (on or off);
  - the tax rate;
  - the usual preparation time;
  - the last order before closing;
  - the largest order taken by phone.
- **A restaurant assistant.** Its own script, built per call from:
  - the restaurant's facts (hours, pickup only, pay at pickup);
  - a compact copy of the **live menu**, the version live when the call starts, with today's sold-out items.

  Its tools: search the menu, add, change and remove items, review the order, place it, and transfer to a person
  (the existing tool).
- **The order is kept on the server** for the call. The assistant never adds up prices:
  - the server checks every item and choice against the menu, and refuses sold-out or unavailable items;
  - it asks for missing required choices ("which size: Small, Medium or Large?");
  - it calculates the subtotal, tax and total in cents.
- **Read back, then place.** The order can be placed only after the caller heard the read-back of exactly this order
  and agreed. Placing checks the restaurant is accepting orders and open long enough. It gives a **confirmation
  number** such as **K-104** and a pickup time.
- **After the order:**
  - the restaurant gets an **email** with the order; it is the kitchen's copy until the kitchen screen exists;
  - the caller gets a **text** if they agreed ("Luigi's Pizza: order K-104 confirmed, $34.18, ready about 6:40 PM.
    Pay at pickup. Reply STOP to opt out.").
- **Allergies.** Allergies are noted on the order and highlighted in the email. The assistant never says a dish is
  safe for an allergy; staff confirm. A medical emergency gets the "call 911" answer.
- **Dashboard:** a call that placed an order shows **"Order placed"** and the order on the call's page (number,
  items, total, pickup time).

## Capabilities

### New Capabilities

- `phone-ordering`: taking a pickup order by phone from the live menu: the order, its price, placing it, the
  confirmation, and what the restaurant and the caller receive.

### Modified Capabilities

None in `openspec/specs/` yet. It extends the unarchived changes:
- `business-types`: the restaurant pack gets its assistant and tools;
- `restaurant-menu`: the live menu is read per call;
- `caller-confirmations`: a new text kind;
- `urgent-lead-notifications`: a new email kind.

**Archive after them.**

## Out of scope

- **The kitchen's live order screen and order statuses** (`kitchen-orders`). In this change, orders reach the
  restaurant by email and are visible on the call's page.
- **Delivery, payments and payment links.**
- **Till system (POS) integration.**
- **Reservations.**
- **Changing an order after it is placed**: the caller calls back and is transferred.
- **Other languages.**
- **Any AWS change.**

## Impact

- **Code:**
  - restaurant ordering settings on the profile;
  - the order model and pricing (Domain);
  - an order session store and an order store with a daily number counter;
  - menu matching;
  - six restaurant tools;
  - the restaurant prompt template;
  - the restaurant pack;
  - the conversation (menu version, order, the outcome `order_placed`);
  - notification and text kinds;
  - the Settings section, the call page and the outcome pill.
- **Tests:**
  - pricing and rounding;
  - matching;
  - every tool rule;
  - the place-order checks;
  - a whole order call through the webhook (the call-script test);
  - alerts and texts;
  - tenant isolation;
  - Vitest tests;
  - break proofs.
- **Cost:** no new service.
  - **Longer prompts:** the menu adds about 2–8k tokens to each assistant turn for a 50–150-item menu, at the model
    provider's per-token price. It is measured in task 6.1, and capped (design P2).
  - **Longer calls:** ordering calls are longer than intake calls, at Vapi's per-minute price.
