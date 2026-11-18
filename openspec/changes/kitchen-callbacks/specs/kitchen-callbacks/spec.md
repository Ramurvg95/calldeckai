# Spec Delta

## Purpose

How a restaurant reaches its callers: callback tasks the kitchen works through, created by the system or the
assistant, numbers that can be called from the screen, and callers who can ask about their own order by phone.

## ADDED Requirements

### Requirement: Unfinished calls become callback tasks

At the end of a restaurant call that took at least one item but placed no order, or that asked for a person and was
not connected, the system SHALL create one callback task for that call and reason, with the caller's name if given,
number, the items, and the time, and SHALL email the restaurant's alert inbox.

#### Scenario: An order not finished
- **WHEN** a call adds Chicken Madras and Garlic Naan and ends without a placed order
- **THEN** a task "Order not finished" lists both items with the caller's number, once, even if the end-of-call report
  arrives twice

#### Scenario: A placed order
- **WHEN** a call ends with a placed order
- **THEN** no "order not finished" task is created

### Requirement: The assistant asks the kitchen to call back

For a change or cancellation of a placed order, or anything only staff can do, the assistant SHALL call
`request_callback` with the reason and a short note, and SHALL tell the caller the kitchen will call them back,
without promising the change.

#### Scenario: Add to an order
- **WHEN** a caller with order C-104 asks to add a naan
- **THEN** a task "Change to order C-104: add a garlic naan" is created, and the caller hears that the kitchen will call

### Requirement: Staff mark a task done once

Members SHALL see today's open tasks first and the done ones after, and SHALL mark a task done with the version they
saw; a task already done by someone else SHALL be shown as done, not marked again.

#### Scenario: Two tablets
- **WHEN** two tablets mark the same task done
- **THEN** one succeeds and the other is told it was already done, with who did it

### Requirement: Callers can ask about their own order

`order_status` SHALL answer with today's orders placed from or for the calling number only: order number, status and
pickup time; with none, it SHALL say there is no order today for this number.

#### Scenario: Is it ready?
- **WHEN** the number that placed C-104 asks whether it is ready, and C-104 is Ready
- **THEN** the assistant hears "C-104: ready for pickup"

#### Scenario: Another number
- **WHEN** a different number asks about C-104
- **THEN** no order is given
