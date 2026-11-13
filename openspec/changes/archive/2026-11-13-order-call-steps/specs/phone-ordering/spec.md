## ADDED Requirements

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
