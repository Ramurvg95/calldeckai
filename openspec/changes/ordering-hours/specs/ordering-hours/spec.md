# Spec Delta

## Purpose

When a restaurant takes phone orders: decided once from its hours and settings, told to the assistant at the start of
the call, and enforced by the ordering tools, so a caller is never taken through an order that cannot be placed.

## ADDED Requirements

### Requirement: Ordering follows the opening hours

Phone ordering SHALL be open only from an opening time until the closing time minus the last-order margin, on days
the restaurant is open, in its time zone, and only while phone orders are switched on. While closed, the assistant
SHALL be told at the start of the call, in words, that ordering is closed and when it opens next, and `add_item` SHALL
refuse with those words.

#### Scenario: Before opening
- **WHEN** a caller asks to order at 2:05 PM on a Tuesday, the restaurant opens 5:30 PM and orders ahead are off
- **THEN** the assistant says phone orders open today at 5:30 PM before any item is added, and `add_item` refuses

#### Scenario: Closed for the day
- **WHEN** a caller calls at 9:10 PM, closing is 9:00 PM, and the next opening is Wednesday 5:30 PM
- **THEN** the assistant says ordering is closed for today and opens Wednesday at 5:30 PM

#### Scenario: Within the last-order margin
- **WHEN** a caller calls at 8:50 PM, closing is 9:00 PM and the last order is 15 minutes before closing
- **THEN** ordering is closed for today

#### Scenario: Open
- **WHEN** a caller calls at 6:00 PM on an open day
- **THEN** items are added and the order can be placed for as soon as possible or a time before closing

### Requirement: Orders ahead are a restaurant's choice

With **Accept orders ahead while closed** on and ordering opening later the same day, callers SHALL be able to order
for pickup after opening; as soon as possible SHALL mean the opening time plus the preparation time. With it off, no
order SHALL be placed while ordering is closed, whatever pickup time is asked.

#### Scenario: Ahead allowed
- **WHEN** orders ahead are on, it is 2:05 PM, ordering opens 5:30 PM and preparation is 20 minutes
- **THEN** items can be added and an as-soon-as-possible order is placed for 5:50 PM

#### Scenario: Ahead not allowed, a later time asked
- **WHEN** orders ahead are off, it is 2:05 PM and the caller asks for pickup at 6 PM
- **THEN** the order is not placed, and the refusal says ordering opens at 5:30 PM

### Requirement: The assistant never substitutes a dish

When a requested dish is not on the menu, the assistant SHALL say so and offer the similar dishes, and SHALL NOT add
a different dish until the caller names it.

#### Scenario: A dish not on the menu
- **WHEN** a caller asks for "chicken biryani" and the menu has Hyderabadi Biryani and Mumtaz Biryani but no chicken
  biryani
- **THEN** `add_item` answers `not_on_menu` with the similar dishes and the instruction to ask which one, and adds nothing
