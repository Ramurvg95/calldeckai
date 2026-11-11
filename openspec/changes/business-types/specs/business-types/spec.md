# Spec Delta

## Purpose

Every business has a type that decides how its assistant is built, which tools it may use and which settings apply,
so new kinds of business are added without changing the shared core.

## ADDED Requirements

### Requirement: Every business has a fixed type
Every business SHALL have the type `home_services` or `restaurant`. A business stored before types existed SHALL be
`home_services`. The type SHALL be chosen when the business is created and SHALL NOT change afterwards.

#### Scenario: Existing business
- **GIVEN** the demo business, stored before this change
- **WHEN** its settings or session are read
- **THEN** its type is `home_services`, and its calls behave exactly as before

#### Scenario: Type cannot be changed
- **WHEN** a settings save names another type than the business has
- **THEN** it is refused with 400 on `businessType`, and nothing is stored

### Requirement: Trades belong to home services
A home-services business SHALL have at least one enabled trade, as today. A restaurant SHALL have none, and its
validation SHALL not mention trades.

#### Scenario: Restaurant created
- **WHEN** a platform admin creates "Luigi's Pizza" with type `restaurant` and no trades
- **THEN** it is created, and its settings have no Services section

#### Scenario: Restaurant with a trade
- **WHEN** a restaurant is created or saved with a trade
- **THEN** it is refused with 400 on `trades` (or `enabledTrades`)

### Requirement: The type decides the assistant and its tools
When a call arrives, the assistant SHALL be built by the business type's pack, with only that pack's tools. A tool call
for a tool the business's type does not offer SHALL be refused with an error the assistant can speak, and SHALL NOT run.

#### Scenario: Home services unchanged
- **WHEN** a call reaches a home-services business
- **THEN** the assistant, its prompt and its five tools are the same as before this change

#### Scenario: A tool outside the type
- **GIVEN** a restaurant
- **WHEN** a tool call for `book_appointment` arrives for its call
- **THEN** the tool does not run, the result is an error, and the refusal is logged with the tool name only

#### Scenario: Restaurant before ordering exists
- **WHEN** a call reaches a restaurant while no ordering pack is available
- **THEN** the caller hears that the number is not set up yet, as for a business without settings

### Requirement: The dashboard knows the type
`/api/me` and `/api/session` SHALL include each business's type, the admin list SHALL show it, and the admin create
form SHALL ask for it. Pages and settings sections that do not apply to the type SHALL not be shown.

#### Scenario: Restaurant settings
- **WHEN** an owner of a restaurant opens Settings
- **THEN** Business, Opening hours, Service area, What the assistant may say, Alerts and Transfers are shown, and
  Services is not
