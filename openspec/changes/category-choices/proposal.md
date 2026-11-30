# Proposal

## Why

On many test calls the assistant never asked how spicy a dish should be. The assistant asks only for a dish's
choices, and 154 of Hyderabad House's 161 dishes have none: a "Spice level" would have to be added to each dish by
hand, and every new dish would need it again. Desserts and drinks must never be asked.

## What Changes

- A category can have **choices for every dish in it** (for example Spice level: Mild, Medium, Hot, Extra hot). Every
  dish in the category, including dishes added later, has them on calls; a dish can opt out ("no category choices").
  A dish's own group with the same name wins over the category's.
- The menu editor sets them on the category, and the opt-out on the dish.
- The assistant asks a shared choice once and offers the same answer for the next dish ("Medium again?"), and uses
  what the caller already said ("a spicy biryani").
- Publishing lists a dish as changed when its category's choices change.

## Capabilities

### New Capabilities
- `category-choices`: choices set once for a category and asked for each of its dishes.

### Modified Capabilities

## Impact

`Menu` (category choices, the dish opt-out, the merged view for calls), the menu validator and cleaning, the two
places a call reads the menu, the restaurant prompt, the menu editor, tests. Stored menus without the new fields read
as before. Deploy: owner-approved. Setting Hyderabad House's categories is an owner step in the editor.

## Out of scope

- Importing category choices from a spreadsheet. Choices per menu section other than categories.
