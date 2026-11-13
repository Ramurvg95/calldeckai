# phone-ordering Specification

## Purpose
How a restaurant's assistant takes a pickup order by phone: only from the live menu, priced by the server, read back
and agreed before it is placed, confirmed with a number, and delivered to the restaurant.

## Requirements

### Requirement: A restaurant's assistant knows its live menu
A call to a restaurant that accepts phone orders SHALL get the restaurant assistant, built from the menu version live
when the call starts, with today's sold-out items. That version SHALL be used for the whole call. A restaurant with no
published menu, or not accepting phone orders, SHALL get an assistant that takes no orders: it gives the hours and
offers a transfer.

#### Scenario: Menu changes during a call
- **GIVEN** a call started while version 3 was live
- **WHEN** version 4 is published during the call
- **THEN** that call still prices from version 3

#### Scenario: Not accepting orders
- **GIVEN** the restaurant switched phone orders off
- **WHEN** a caller asks to order
- **THEN** the assistant says it cannot take orders by phone now, gives the hours, and offers to transfer

### Requirement: Only menu items, with their required choices, are ordered
Adding an item SHALL find it on the call's menu by name. It SHALL:
- refuse an item that is not on the menu, not offered, outside its hours, or sold out today, naming alternatives
  from the same category;
- require every required choice, answering with the missing group and its options;
- refuse options that are not in the group, or more picks than the group allows.

#### Scenario: Missing size
- **WHEN** the caller asks for "a Margherita pizza" and Size is required
- **THEN** nothing is added, and the answer asks which size, naming Small, Medium and Large

#### Scenario: Sold out
- **GIVEN** Tiramisu is sold out today
- **WHEN** the caller asks for a Tiramisu
- **THEN** it is not added, and the answer says it is sold out today and names another dessert

#### Scenario: Not on the menu
- **WHEN** the caller asks for a dish the menu does not have
- **THEN** it is not added, and the answer says so and offers similar items found on the menu

### Requirement: The server prices the order
Each line SHALL cost the item's price plus its chosen options' changes, times the quantity. The subtotal SHALL be the
sum of the lines, and the tax SHALL be the restaurant's rate applied to the subtotal, rounded half up to the cent.
The total SHALL be the subtotal plus the tax. The assistant SHALL read amounts only from the server's answers.

#### Scenario: Total read back
- **GIVEN** a tax rate of 8.25%
- **WHEN** the order is 2 large Margherita pizzas ($12.00 + $6.00 each) and 1 Lemonade ($3.00)
- **THEN** the review says subtotal $39.00, tax $3.22, total $42.22

### Requirement: An order is placed only after its read-back is agreed
Placing SHALL require that the order was reviewed (read back) after its last change and that the caller agreed.
It SHALL also require:
- the caller's name;
- a callback number (the caller id unless another is given);
- the restaurant accepting phone orders;
- the pickup time falling within today's opening hours, at least the preparation time from now and before the last
  order time;
- the order within the phone-order limits.

Placing twice in one call (a repeated tool call) SHALL create one order.

#### Scenario: Changed after the read-back
- **GIVEN** the order was read back
- **WHEN** the caller adds a drink and the assistant tries to place the order
- **THEN** it is refused until the order is read back again

#### Scenario: Too late
- **GIVEN** the restaurant closes at 10:00 PM, the last order is 15 minutes before closing, and preparation takes 20
  minutes
- **WHEN** a caller orders at 9:50 PM
- **THEN** it is refused, saying the kitchen has stopped taking orders, and offers a transfer

### Requirement: A placed order gets a confirmation number and reaches the restaurant
A placed order SHALL get a confirmation number unique for the restaurant that day, such as K-104, and a pickup time.
The answer SHALL give both. The restaurant's alert addresses SHALL get an email with the number, items with their
choices and notes, the total, the pickup time, the caller's name and number, and any allergy note highlighted. If the
caller agreed, the caller SHALL get a confirmation text with the number, total and pickup time.

#### Scenario: Order placed
- **WHEN** the caller agrees to the read-back and gives their name
- **THEN** the order is stored with a number, the call shows "Order placed", the restaurant is emailed, and the
  assistant says the number, the total and the pickup time

#### Scenario: Allergy noted
- **WHEN** the caller says "no peanuts, I'm allergic" for an item
- **THEN** the note is on the item, the email highlights it as an allergy, and the assistant says the staff will
  confirm, without saying the dish is safe

### Requirement: Orders belong to one restaurant
Orders, order sessions and confirmation numbers SHALL be stored per restaurant from the tenant context. A tool call
SHALL never read or change another restaurant's menu or orders.

#### Scenario: Two restaurants at once
- **WHEN** two restaurants take orders at the same moment
- **THEN** each gets its own numbers, and neither's orders or menu appear in the other's calls or pages

### Requirement: The caller answers the order questions before it is placed
Placing an order SHALL require, besides the agreed read-back, the caller's answers about the pickup time ("as soon
as possible" or a time today), the callback number (the calling number confirmed, or another given) and a text
confirmation (yes or no). A missing answer SHALL NOT be assumed: the order SHALL NOT be placed, and the answer SHALL
name every missing question at once. The read-back answer SHALL list these questions. Caller details SHALL NOT be
logged.

#### Scenario: Placed without asking
- **GIVEN** the order was read back and the caller agreed
- **WHEN** the assistant places it with a name, but no pickup time, no callback confirmation and no text answer
- **THEN** it is not placed, and the answer names the pickup time, the callback number and the text as questions to ask

#### Scenario: All answered
- **GIVEN** the order was read back and the caller agreed
- **WHEN** the assistant places it with the name, "asap", the calling number confirmed and the caller's no to a text
- **THEN** it is placed for pickup as soon as possible, at the calling number, and no text is sent

#### Scenario: Another number given
- **GIVEN** the caller said the calling number is not the best one and gave another
- **WHEN** the assistant places the order with that number, a pickup time and a text answer
- **THEN** it is placed with the number given, and the text, if wanted, goes to that number

#### Scenario: Questions named after the read-back
- **WHEN** the assistant reads the order back
- **THEN** the answer tells it to ask, once the caller agrees, the name, the callback number, the pickup time and
  whether they would like a text

### Requirement: Menu answers are short
When a caller asks what is on the menu, the assistant SHALL name at most four dishes in one answer, with their
prices and without descriptions, and then offer to tell them more. A menu search SHALL return at most four dishes
and say how many more match. Descriptions and choices SHALL be given when the caller asks about a dish.

#### Scenario: What biryanis do you have
- **GIVEN** a menu with six biryanis
- **WHEN** the caller asks what biryanis there are
- **THEN** the search returns four of them with their prices and says two more match, and the assistant names those
  four without descriptions and asks if they would like to hear the others or more about one
