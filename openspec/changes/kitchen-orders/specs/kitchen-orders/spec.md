## ADDED Requirements

### Requirement: Staff see the day's orders as they arrive
A restaurant's members SHALL see the orders of its current day (in its time zone) grouped as New, Accepted and Ready,
with the done ones listed apart. Each order SHALL show its number, pickup time, items with choices and notes (allergy
notes highlighted), the customer's name and phone, and how long ago it was placed. A new order SHALL appear on an
open screen within about 10 seconds, marked as new. Other businesses' orders SHALL never be shown.

#### Scenario: A new order arrives
- **GIVEN** the Orders page is open
- **WHEN** a caller places order C-102
- **THEN** within about 10 seconds C-102 appears under New, highlighted, and a sound plays if the person switched
  sound on

#### Scenario: Another restaurant
- **GIVEN** two restaurants each have orders today
- **WHEN** a member of one opens the Orders page
- **THEN** only that restaurant's orders are listed

### Requirement: Orders move forward through their statuses
An order SHALL move New → Accepted → Ready → Picked up, one step at a time, and SHALL be cancellable with a reason
until it is picked up. Each change SHALL name the order's version and SHALL be refused if the order changed since. It
SHALL be logged without the caller's details.

#### Scenario: Two tablets at once
- **GIVEN** order C-101 is New on two tablets
- **WHEN** one marks it Accepted and the other then marks it Accepted too
- **THEN** the second change is refused as outdated, and that tablet shows the order as Accepted

#### Scenario: Cancelled
- **WHEN** staff cancel C-101 with the reason "caller cancelled"
- **THEN** it leaves the active columns, appears under Done as cancelled with its reason, and does not count in the
  day's revenue, and the call page shows it as cancelled

#### Scenario: A step skipped
- **WHEN** a request marks a New order as Picked up
- **THEN** it is refused, and the order stays New

### Requirement: The day's summary counts what was sold
The Orders page SHALL show the day's number of orders and their revenue (totals with tax), excluding cancelled
orders.

#### Scenario: A day with a cancellation
- **GIVEN** today has orders of $23.82 and $66.03, and a cancelled one of $15.16
- **THEN** the summary shows 2 orders and $89.85

### Requirement: The caller is told when their order is ready
When an order becomes Ready, the caller SHALL get a text saying it is ready for pickup, if and only if they agreed to
texts on the call and have not opted out. The text SHALL be sent at most once per order, through the same claims,
consent and opt-out handling as the other caller texts. A text that cannot be sent SHALL be recorded with its reason.

#### Scenario: Agreed to texts
- **GIVEN** the caller of C-101 agreed to texts
- **WHEN** staff mark C-101 Ready
- **THEN** the caller gets "Hyderabadi House: your order C-101 is ready for pickup." once

#### Scenario: Did not agree
- **GIVEN** the caller of C-102 said no to texts
- **WHEN** staff mark C-102 Ready
- **THEN** no text is sent, and the call page shows it as not sent: no consent
