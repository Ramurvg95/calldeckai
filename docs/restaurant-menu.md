# Restaurant menu

How a restaurant's menu is set up and kept up to date (change `restaurant-menu`). The assistant will take phone orders
only from this menu, at its prices; ordering comes in `phone-ordering`.

## What a menu holds

| Part | Holds |
|---|---|
| **Categories** | In order, for example Pizzas, Starters, Drinks. |
| **Items** | In order within a category, each with: a name; an optional description; a price; dietary tags as the restaurant states them (`vegetarian`, `vegan`, `gluten_free`, `contains_nuts`, `spicy`, `halal`, `kosher`); available or not; optionally the hours it is available (lunch only); and choice groups. |
| **Choice groups** | "Size: pick exactly 1" (required) or "Toppings: up to 5" (optional), with options that can change the price (+$3.00, or −$0.50). |

The assistant will never call a dish "safe" for an allergy: tags are what the restaurant states, and allergies go to
staff.

## Choices for every dish in a category (category-choices)

A category can carry choices that every dish in it gets on calls, for example **Spice level: Mild, Medium, Hot,
Extra hot** (required) on Biryani, Appetizers and the entrées, and nothing on Desserts or Beverages.

- **Editor:** each category has "Choices for every dish in this category", with a one-click **Add spice level**.
  Dishes added to the category later get them too. A dish can untick "Ask the category's choices" (a naturally mild
  dish). A dish's own group with the same name is used instead of the category's.
- **On calls:** the assistant sees each dish with its own choices, then its category's. It asks a shared choice for
  the first dish and offers the same answer for the next ("Medium again for the chicken 65?"); a choice said with the
  dish is used without asking.
- **Orders and the kitchen:** the chosen option is stored on the order line like any choice: "Chicken biryani
  (Single, Medium)" in the email and on the Orders screen.
- **Limits:** a category's groups are checked like a dish's; with them, a dish may still have at most 10 groups.
  Publishing lists a category's dishes as changed when its choices change. Spreadsheet import does not set them.

## Draft, publish, versions

- **Edits go to the draft.** The live menu, which calls use, changes only when someone publishes. The Menu page shows
  how many changes are unpublished.
- **Publishing** checks the whole menu, lists what changed, and makes it the next version. A call keeps using the
  version that was live when it started.
- **Versions:** the last 20 are kept, and any of them can be restored to the draft and published again.
- **Who:** only owners and platform admins change the draft, publish and restore. Staff see the live menu.

## Sold out today

Any member, kitchen staff included, can mark an item **sold out** with one click. It takes effect at once, with no
publishing, and clears itself at midnight in the restaurant's time zone.

- **Late-night places:** a place open past midnight sees the marks clear at midnight.
- **Logs:** each mark is logged with the member and the item id.

## Importing a spreadsheet

The quickest start: paste or upload CSV (Excel and Google Sheets both save it: "File → Download → CSV").

- **Preview first:** nothing is saved until the preview has no problems and you accept it.
- **Replace or add:** **Replace** makes the file the whole draft. **Add** adds its items, joining categories with the
  same name.
- **Example:** [examples/menu-example.csv](examples/menu-example.csv).

| Column | Holds | Required |
|---|---|---|
| `Category` | The category's name | yes |
| `Item` | The item's name | yes |
| `Price` | `12.50`, `$12.50` or `12` | yes |
| `Description` | Free text | no |
| `Tags` | Separated by commas, such as `vegetarian, spicy`. "gluten free" also works. | no |
| `Choices` | Choice groups, written as below | no |

Columns may be in any order and any upper or lower case.

### Writing choices

```
Size*: Small, Medium +3.00, Large +6.00 | Toppings (0-5): Olives +1.50, Ham +2.00 | Sauce: Garlic, Chili
```

- **Groups** are separated by `|`. Each is a name, then `:`, then its options separated by commas.
- **Required or optional:**
  - `Size*`: the `*` means pick exactly one (required).
  - `Toppings (0-5)`: pick from 0 to 5. `(1-2)` means at least one, at most two.
  - `Sauce` (no mark): optional, any number of its options.
- **Prices:** an option's price change follows its name: `+3.00`, `+$3`, or `-0.50` for less. No price means no change.
- **Quotes:** put the whole `Choices` cell in double quotes, because it contains commas. Spreadsheet programs do this
  for you. A row with more cells than the header is refused, so that a lost option never goes unnoticed.

### Problems

Every problem names its CSV line (line 1 is the header). For example:
- "Line 7: Price 'twelve' is not an amount such as 12.50."
- "'Size' on 'Margherita pizza': the maximum (2) is below the minimum (3)."

The menu rules are the same as on the Menu page:
- prices from $0 to $10,000;
- no repeated names in a category or group;
- at most 500 items in 50 categories;
- at most 10 choice groups per item, and 30 options per group;
- an item cannot cost less than $0 with its cheapest choices.

## Size

A menu is stored compressed, up to 300 KB.
- **Measured:** 500 items with 7,500 options take about 264 KB.
- **Typical menus** of 50–150 items are far smaller.
- **A larger menu** is refused with "The menu is too large".
