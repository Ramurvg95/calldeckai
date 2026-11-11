# Spec Delta

## Purpose

What a restaurant's menu holds, how it is edited, published and imported, and how items are marked sold out, so the
assistant can later take orders only for what the restaurant really offers at the price it set.

## ADDED Requirements

### Requirement: A menu holds categories, items and choices
A restaurant's menu SHALL hold categories in order, and each category its items in order. Each item SHALL have:
- a name, an optional description and a price in whole cents;
- dietary tags as stated by the restaurant;
- whether it is available, and optionally the hours it is available;
- choice groups with a minimum and maximum number of picks, whose options may add to the price.

#### Scenario: Item with a required size
- **WHEN** an owner adds "Margherita pizza" at $12.00 with "Size: pick exactly 1" of Small (+$0), Medium (+$3.00)
  and Large (+$6.00)
- **THEN** the item is in the draft with that group and those prices in cents

### Requirement: An invalid menu is refused with every problem named
A menu SHALL be refused, with one error per problem naming the item, group or option, when:
- a price is negative or above $10,000;
- a required group has no options;
- a maximum is below a minimum;
- a name repeats within its category or group;
- a size limit is exceeded.

#### Scenario: Invalid choice group
- **WHEN** a group "Toppings" has a maximum of 2 and a minimum of 3
- **THEN** publishing is refused with an error naming the item and the group, and the live menu is unchanged

### Requirement: Edits go to a draft and take effect when published
Members with the owner role, and platform admins, SHALL edit a draft. Publishing SHALL validate the draft, store it as
the next version and make it live. The live menu SHALL change only by publishing (or restoring then publishing). The
last 20 versions SHALL be kept, and any of them SHALL be restorable to the draft. The draft SHALL be versioned like the
settings, so a save based on an older draft is refused.

#### Scenario: Unpublished change
- **GIVEN** the live menu has "Margherita pizza" at $12.00
- **WHEN** the owner changes the price to $13.00 in the draft and does not publish
- **THEN** the live menu still says $12.00, and the Menu page shows one unpublished change

#### Scenario: Publish
- **WHEN** the owner publishes
- **THEN** the live menu is the next version with $13.00, and the page shows it was published by them and when

#### Scenario: Staff cannot edit the draft
- **WHEN** a staff member saves or publishes the draft
- **THEN** the response is 403 and nothing changes

### Requirement: Items can be marked sold out for the day
Any member of the restaurant SHALL be able to mark an item sold out or available again. It SHALL take effect on the
live menu at once, without publishing. A sold-out mark SHALL end at the start of the next day in the restaurant's time
zone.

#### Scenario: Kitchen marks an item sold out
- **WHEN** a staff member marks "Tiramisu" sold out at 7:15 PM
- **THEN** the live menu shows Tiramisu as sold out, and the change is logged with the member and the item id

#### Scenario: Next day
- **GIVEN** Tiramisu was marked sold out yesterday
- **WHEN** the live menu is read after midnight in the restaurant's time zone
- **THEN** Tiramisu is available

### Requirement: A menu can be imported from a spreadsheet
An owner or admin SHALL be able to import CSV text into the draft, replacing it or adding to it. The import SHALL first
show what it would create and every problem with its row number, and SHALL change the draft only when accepted with no
errors.

#### Scenario: Import with an error
- **WHEN** row 7 has the price "twelve"
- **THEN** the preview lists "Row 7: price 'twelve' is not an amount such as 12.50", and the draft is unchanged

#### Scenario: Import accepted
- **WHEN** a CSV of 40 items in 5 categories with no errors is accepted as a replacement
- **THEN** the draft holds exactly those categories, items and choices, ready to publish

### Requirement: Menus belong to one restaurant
Every menu operation SHALL act on the signed-in member's own restaurant, or, in the admin area, on the restaurant
named in the address, for platform admins only. A business that is not a restaurant SHALL have no menu, and its menu
endpoints SHALL answer 404.

#### Scenario: Another restaurant's menu
- **WHEN** an owner of restaurant A requests the menu with any other business's id in the query string or header
- **THEN** only restaurant A's menu is returned, or 403 for a header naming a business they are not a member of
