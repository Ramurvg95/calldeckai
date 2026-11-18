# Spec Delta

## Purpose

How the restaurant assistant understands callers and speaks: dishes said with their choices, pickup times in minutes,
names checked, returning callers recognised, the restaurant's words listened for, and honest suggestions.

## ADDED Requirements

### Requirement: Dishes are understood with their choices

`add_item` SHALL find a dish when the caller's words are in its name and its options, and SHALL count an option said
with the dish as chosen, unless a word names options in two groups.

#### Scenario: A variety that is a choice
- **WHEN** the caller asks for "mango lassi" and the menu has Lassi (Flavor: Mango, Strawberry) and Mango Chutney
- **THEN** one Lassi with Mango is added

### Requirement: Pickup in minutes from now

`place_order` SHALL accept a pickup in minutes from now, and a refused pickup SHALL name the earliest possible time.

#### Scenario: In 30 minutes
- **WHEN** at 6:00 PM, with 20 minutes' preparation, the caller says "in 30 minutes"
- **THEN** the order is placed for 6:30 PM

#### Scenario: Not possible
- **WHEN** the caller says "1 30" at 6:00 PM
- **THEN** the order is refused with "the earliest pickup is 6:20 PM"

### Requirement: Returning callers are offered their name

After an order, the system SHALL remember the order's name for the calling number at that restaurant, and the next
call's assistant SHALL ask whether the order is for that name at the name question, never before. Another restaurant,
or another number, SHALL never get it.

#### Scenario: A second call
- **WHEN** a number that ordered as Priya calls again
- **THEN** the assistant is told to ask "Is this order for Priya again?"

### Requirement: A restaurant's calls listen for its menu words

A restaurant call's speech recognition SHALL be given the restaurant's name and its menu's distinctive words, at most 50.

#### Scenario: Hyderabad House
- **WHEN** a call reaches a restaurant whose menu has biryani
- **THEN** the key terms start with the restaurant's name and include "biryani", and not home-services danger words
