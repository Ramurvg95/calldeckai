# Proposal

## Why

The owner's last real order call (E-104, 2026-11-13, recorded in the archived change `order-call-steps`, task 4.2)
placed the order correctly, but had three moments a caller would notice:

1. **The callback question was asked twice.** The caller had already said yes, and the assistant asked "Is the number
   you are calling from the best callback number?" again.
2. **"I don't have the full menu list right now"** was the answer to "What are the options you have?". It is untrue:
   the whole menu is in the assistant's instructions. The search for "options" matched no dish, and its empty answer
   ("Nothing on the menu matches") left the assistant to improvise.
3. **A portion was chosen for the caller.** The mutton biryani needs a portion (Single or Family). The caller said "I
   need only 1 mutton biryani", and the assistant recorded "Single", which the caller never said.

Separately, the dashboard's sign-in page still says "Your AI receptionist for plumbing, HVAC and electrical work",
which does not fit restaurants.

## What Changes

- **Each question once:**
  - the restaurant prompt says to ask each order question once, and to move on as soon as it is answered;
  - the read-back answer's list of questions says the same.
- **Never "no menu":**
  - the prompt says the full menu is in the instructions, so the assistant never says it is unavailable;
  - a broad question ("What do you have?") is answered with the menu's categories, then an offer to go through one
    of them.
- **An empty search gives the categories:** when `search_menu` finds no dish, its answer lists the menu's category
  names and tells the assistant to offer them. It no longer says only "Nothing on the menu matches".
- **No choice made for the caller:**
  - the prompt says to pass only choices the caller named, and to ask again, naming the options, when an answer
    does not name one ("just one" is a quantity, not a portion);
  - `add_item`'s `ask` answer for a missing required choice says the same.
- **Neutral sign-in wording:** the sign-in side panel speaks to any local business, without a trade list, so it fits
  home services and restaurants alike.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `phone-ordering`: added requirements:
  - a broad menu question, and a search that matches nothing, is answered with the menu's categories;
  - the assistant never chooses an option the caller did not name, and asks each order question once.

## Impact

- **Prompt:** `workflows/prompts/restaurant-assistant.v1.md`, the ordering rules.
- **Tools:** `SearchMenuTool` (categories when nothing matches), `OrderReplies` (the missing-choice answer),
  `ReviewOrderTool.ReviewSay`.
- **Web:** `web/src/pages/SignInPage.tsx`, the side panel text.
- **Tests:** prompt tests, ordering tool tests and web tests, with break proofs.
- **Not changed:** the server's ordering rules, storage, alerts, home services' prompt.
- **Verification limit:** the server cannot hear the call, so items 1 and 3 are prompt behaviour. They are confirmed
  only on the owner's next real call, once AWS hosting or a tunnel is available.
