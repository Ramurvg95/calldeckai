# Proposal: ordering-hours

## Why

The manager's test calls on the pilot (2026-11-17, 13:39 and 14:05 CST, Hyderabad House open 17:30–21:00) showed:

- **The assistant took a whole order while closed.** It added items, read the order back and asked name, callback,
  pickup and text, and only `place_order` refused. The prompt says ordering is off only when `acceptingOrders` is off;
  the hours were left for the model to work out from the listed times, and it did not.
- **The refusal was wrong.** "The kitchen has stopped taking orders for today", when ordering opened at 17:30 that day.
- **The opposite gap:** a requested time ("6 PM") while closed was accepted, an order ahead nobody chose to allow.
- **A silent swap:** "chicken biryani" is not on the menu; `add_item` answered `not_on_menu` with similar dishes, and
  the assistant added Hyderabadi Biryani without asking.

## What Changes

- **One rule for "ordering now"** (`OrderingWindow`): open (until the last-order time), closed and opening later today,
  or closed for today (and when it opens next). From the hours, `lastOrderMinutesBeforeClose` and `acceptingOrders`.
- **Told at the start of the call:** the restaurant prompt states the status in words ("Phone orders are CLOSED right
  now. They open today at 5:30 PM.") and tells the assistant to say so before taking any items.
- **Enforced by the tools:** `add_item` refuses while ordering is closed (unless orders ahead are allowed, below), with
  the exact words; `place_order` uses the same rule, and its refusal names the right time.
- **A setting: Accept orders ahead while closed** (`ordering.acceptOrdersAhead`, off by default). When on and ordering
  opens later today, callers may order for pickup after opening: "as soon as possible" is the opening time plus the
  preparation time.
- **No silent swaps:** `not_on_menu` tells the assistant to ask which of the similar dishes the caller wants and not to
  add one until the caller names it; the prompt says the same.

## Impact

- Domain: `OrderingSettings.AcceptOrdersAhead`. Application: `OrderingWindow`, `OrderingService` (add, place,
  pickup), `RestaurantPromptBuilder`. API: tool replies. Web: the setting. Prompt template v1 rules.
- Old profiles read the new field as off: today's behaviour minus the accidental order ahead.
