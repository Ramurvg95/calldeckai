# Design: Restaurant menu

## Context

See proposal.md. Built on:
- `business-types`: a restaurant is a business of type `restaurant`, with a pack and its own Settings sections;
- `tenant-onboarding`: roles (owner, staff), the admin area that reaches a business by id, and audit logging;
- `business-settings`: versioned saves with conflict answers, the field-error format, and the page patterns (save
  bar, error summary, leave warning).

Storage is the single DynamoDB table. Tenant items are `T#{tenant}`, through the guarded tenant table. A DynamoDB item
is at most **400 KB**.

## Goals / Non-Goals

**Goals:**
- a menu model rich enough for real ordering (required choices, price changes, availability) and strictly validated;
- no surprise during a call: the live menu changes only by publishing;
- sold-out works in seconds from the kitchen;
- a restaurant gets online from a spreadsheet in minutes.

**Non-Goals:** ordering, totals and tax; AI menu reading; till-system import; combos; photos.

## Decisions

### M1. The model (Domain)

```
Menu { Categories[] }
Category { Id, Name, Items[] }
Item { Id, Name, Description?, PriceCents, Tags[], Available (bool), AvailableHours[]? , ChoiceGroups[] }
ChoiceGroup { Id, Name, Min, Max, Options[] }        // Min ≥ 1 makes it required
Option { Id, Name, PriceDeltaCents }
```

- **Ids:** stable, generated on creation (`it_` + 10 random base32 characters, and so on), never reused, so a later
  order can always say which item it was. Names can change without breaking anything.
- **Money:** `PriceCents` from 0 to 1,000,000; `PriceDeltaCents` from -100,000 to 100,000. The item's price plus its
  options must not be negative.
- **Availability:** `AvailableHours` are intervals in the restaurant's time zone, like the opening hours (lunch-only
  items). Absent means "whenever the restaurant is open".
- **Tags:** from a fixed list, shown as "stated by the restaurant": `vegetarian`, `vegan`, `gluten_free`,
  `contains_nuts`, `spicy`, `halal`, `kosher`. The assistant will never call a dish "safe" (`phone-ordering`).
- **Limits** (`MenuLimits`, configurable like `ProfileLimits`):

  | Limit | Value |
  |---|---|
  | Categories | 50 |
  | Items | 500 |
  | Choice groups per item | 10 |
  | Options per group | 30 |
  | Names | 80 characters |
  | Descriptions | 300 characters |
  | Compressed size | 300 KB (see M2) |

- **Validation:** `MenuValidator` returns field errors with paths, for example
  `categories[2].items[4].choiceGroups[0].max`, and the page maps them back to the field, as the settings hours do.

### M2. Storage

| Item | Key | Holds |
|---|---|---|
| Draft | `T#{t}` / `MENU#DRAFT` | the menu (gzip JSON, binary), `Version`, `UpdatedAtUtc`, `UpdatedBy` |
| Published version | `T#{t}` / `MENU#V#{0000000042}` | the menu (gzip JSON), `PublishedAtUtc`, `PublishedBy` |
| Live pointer | `T#{t}` / `MENU#LIVE` | `Version` of the live published menu |
| Sold out | `T#{t}` / `MENU#SOLDOUT` | `LocalDate` (yyyy-MM-dd in the restaurant's time zone), item ids |

- **Compression.** The JSON is gzip-compressed. Menu text compresses well, and a large menu (500 items) is expected
  to stay far below 300 KB compressed. To be measured in task 1.2 with a generated 500-item menu.
  - Above 300 KB compressed, the save is refused with "The menu is too large". This leaves room under the 400 KB item
    limit.
  - *Alternative:* splitting a menu over several items, or keeping menus in S3. Rejected for now: more writes and
    reads per call, and S3 is a new AWS service. To be revisited if real menus come near the limit.
- *Measured (task 1.2):* a 500-item menu with 1,500 choice groups and 7,500 options compresses to **264 KB** with
  realistic wording, and to **412 KB** in the worst case (random letters). So a menu of that size fits, but not
  "far below". Typical menus (50–150 items) are far smaller.
  - The random ids (about 9,500 of 13 characters) are a large share of the size.
  - The documented next step, if real menus come near the limit, is **shared choice groups**: "Size" defined once and
    used by every pizza. It is also how till systems model it, and easier to edit.
- **Publish** is one transaction:
  1. put `MENU#V#{n+1}` (condition: absent);
  2. update `MENU#LIVE` to `n+1` (condition: still `n`);
  3. an update of the draft, with the condition that it is still at the version the user published and not
     published yet; the update records it as published (`PublishedAs`).

  *Found in task 1.2:* without the "not published yet" condition, two publishes of the same draft both succeeded, as
  versions n+1 and n+2. Saving the draft again clears the mark.

  Old versions beyond 20 are deleted afterwards (best effort).
- **Draft saves** use the conditional version check from business-settings (S1): 409 with the current draft.
- **Sold out:** a write sets `LocalDate` to today in the restaurant's time zone. A read whose today differs treats the
  list as empty, so the next day starts clean with no job to run.

### M3. API

Members' own restaurant, through the membership filter:

| Endpoint | Who | Does |
|---|---|---|
| `GET /api/menu` | members | the live menu, with sold-out marks applied, its version and when and by whom it was published |
| `GET /api/menu/draft` | members | the draft, its version, and the changes against live (`changes`: added, changed and removed items by id) |
| `PUT /api/menu/draft` | owners | save the whole draft `{ version, menu }`: 400 by path, 409 on a stale version |
| `POST /api/menu/publish` | owners | `{ draftVersion }`: 400 if invalid, 409 if the draft changed |
| `GET /api/menu/versions` | members | the kept versions |
| `POST /api/menu/versions/{n}/restore` | owners | copy that version into the draft |
| `PUT /api/menu/sold-out/{itemId}` | members | `{ soldOut: true/false }` |
| `POST /api/menu/import` | owners | `{ csv, mode: "replace" | "add", accept: false/true }`. With `accept: false`, the preview: what would be created, and errors by row. With `true` and no errors, it saves the draft. |

- **Admin area:** the same endpoints under `/api/admin/businesses/{id}/menu/*` for platform admins, audited as
  `Admin {id} menu published for business {t}: version 43`.
- **Other business types:** any menu endpoint answers 404 for a business that is not a restaurant.
- **Logs:** they name item ids and versions, never prices or text (menus are not personal data, but the rule stays
  simple: ids only).

### M4. The CSV format

One row per item. Columns, with headers required in any order:

| Column | Holds |
|---|---|
| `Category` | the category name |
| `Item` | the item name |
| `Description` | optional |
| `Price` | `12.50` |
| `Tags` | optional, separated by commas |
| `Choices` | optional choice groups |

**The `Choices` format** is `Group[*][(min-max)]: Option [+price], …`, with groups separated by `|`:
- `*` means pick exactly one;
- `(0-5)` sets the minimum and maximum.

For example: `Size*: Small, Medium +3.00, Large +6.00 | Toppings (0-5): Olives +1.50, Ham +2.00`.

**Parsing:**
- quoted fields, commas and line breaks follow RFC 4180, parsed by our own small parser (no new dependency);
- the importer is pure and testable;
- `replace` builds a new draft, and `add` appends categories and items, matching categories by name;
- ids are generated for everything imported.

### M5. The Menu page

- **Route:** `/menu`, shown in the sidebar for restaurants only, and in the admin area as a tab of a restaurant's
  page.
- **Left:** the categories, with add, rename, reorder (move up and down buttons, accessible without drag and drop)
  and remove.
- **Right:** the items of the chosen category. Each row shows the name, the price, the tags, how many choice groups
  it has, and a **Sold out today** switch, which every member sees.
- **Item editor:** a panel with the name, description, price, tags, availability hours (the same hours editor as
  Settings), and choice groups with options and price changes.
- **Top bar:** "Live: version 42, published Nov 11 by you", the number of unpublished changes, Discard, Save draft,
  and Publish. Publish shows the changes list first.
- **Import:** paste or upload CSV; the preview table lists the errors by row, then Accept.
- **Callers' summary:** "Callers can order 42 items in 6 categories; 1 is sold out today."
- **Patterns** come from Settings: field errors with a summary and focus, the 409 conflict choices, and a leave
  warning for unsaved draft edits.
- **Staff** see the live menu and the sold-out switches only.

## Risks / Trade-offs

- **[A huge menu exceeds the item limit]** → It is measured (task 1.2) and limited at 300 KB compressed with a clear
  message, and split storage is the documented next step.
- **[Prices edited by mistake go live]** → Only publishing changes the live menu, it lists the changes first, and the
  last 20 versions can be restored.
- **[CSV is fiddly for owners]** → The format is documented with a downloadable example, every error names its row,
  and nothing is saved until the preview is clean. AI reading of PDFs comes later.
- **[A sold-out mark set late at night carries into the next day]** → The day is the restaurant's local date. A
  restaurant open past midnight would see marks clear at midnight. Accepted for v1 and noted for bars and late-night
  places.

## Migration Plan

New items only. Home-services businesses are untouched.
