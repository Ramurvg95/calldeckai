# Spec Delta

## Purpose

How a caller changes the pickup time of the order they just placed, and how the kitchen and the caller are told.

## ADDED Requirements

### Requirement: Change the pickup time on the same call
The assistant SHALL be able to change the pickup time of the order placed on the same call, once, while its status is
New. The new time SHALL pass the same checks as a new order. Otherwise the change SHALL be refused with words that
offer the kitchen callback.

#### Scenario: Changed
- **WHEN** order W-101 was placed for 6:30 PM on this call, is still New, and the caller asks for 7 PM
- **THEN** the order's pickup is 7:00 PM, the old time is kept, and the assistant tells the caller the new time

#### Scenario: Kitchen already started
- **WHEN** the kitchen has accepted the order
- **THEN** the time is not changed and the assistant offers the kitchen callback

#### Scenario: Second change
- **WHEN** the pickup time was already changed on this call
- **THEN** the time is not changed and the assistant offers the kitchen callback

#### Scenario: Impossible time
- **WHEN** the new time is before the earliest or after the latest pickup
- **THEN** the time is not changed and the assistant is given both limits and told to try again with the caller's next time

### Requirement: The kitchen and the caller are told
A changed pickup SHALL send the kitchen an email naming the order, the old and the new time, once; and, with the
caller's text consent, one text "<business> via Calldeck AI: order <number> pickup is now <time>. ... Reply STOP to
opt out."

#### Scenario: Notices
- **WHEN** the pickup of W-101 changes from 6:30 PM to 7:00 PM and the caller agreed to texts
- **THEN** the kitchen gets one email with both times and the caller one text with the new time

### Requirement: Names and endings on the call
For a caller without a saved name, the assistant SHALL spell the name back once before using it. After every answer
the assistant SHALL ask a question or say goodbye.

#### Scenario: New caller's name
- **WHEN** a new caller gives the name "Manju"
- **THEN** the assistant asks "Is that M-A-N-J-U?" and uses the name the caller confirms
