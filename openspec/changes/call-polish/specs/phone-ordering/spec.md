## ADDED Requirements

### Requirement: A broad menu question is answered with the categories
When a caller asks what is on the menu without naming a dish, or a menu search matches no dish, the assistant SHALL
name the menu's categories and offer to go through one. It SHALL NOT say that the menu is unavailable. A menu search
that matches no dish SHALL answer with the menu's categories.

#### Scenario: What are the options
- **GIVEN** a menu with biryanis, starters, curries, breads, desserts and drinks
- **WHEN** the caller asks "What are the options you have?"
- **THEN** the search for it returns those six categories, and the assistant names them and asks which to hear about

### Requirement: The caller's choices are never made for them
The assistant SHALL pass to the order only the choices the caller named. When the caller's answer to a required choice
does not name one of its options, the assistant SHALL ask again, naming the options. It SHALL ask each order question
once and move on when it is answered.

#### Scenario: A quantity is not a portion
- **GIVEN** the mutton biryani needs a portion, Single or Family
- **WHEN** the caller answers the portion question with "I need only 1 mutton biryani"
- **THEN** the assistant asks again whether they want Single or Family, and records the portion only when they name
  one
