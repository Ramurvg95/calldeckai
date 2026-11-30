# Spec Delta

## Purpose

Choices a restaurant sets once for a whole menu category, asked for each dish in it, so a common question such as
spice level is asked for the right dishes without editing each one.

## ADDED Requirements

### Requirement: Category choices apply to every dish in the category
A category's choice groups SHALL apply on calls to every dish in it, including dishes added later, unless the dish
opts out. A dish's own group with the same name (ignoring case) SHALL be used instead of the category's.

#### Scenario: Biryani asks, dessert does not
- **WHEN** the Biryani category has a required "Spice level" and Desserts has none, and the caller orders a chicken
  biryani and a gulab jamun
- **THEN** the assistant is asked to get a spice level for the biryani and nothing for the gulab jamun

#### Scenario: A dish opts out
- **WHEN** a dish in a category with Spice level opts out of category choices
- **THEN** no spice level is asked for it

### Requirement: Kept with the order
A chosen category option SHALL be stored on the order line and shown to the kitchen like any other choice.

#### Scenario: Kitchen sees it
- **WHEN** a biryani is ordered with spice level Medium
- **THEN** the kitchen email and the Orders screen show "Chicken biryani (Medium)"

### Requirement: Asked once per call where it fits
The assistant SHALL ask a shared choice for the first dish and offer the caller's earlier answer for the next dish,
and SHALL use an option the caller already said with the dish.

#### Scenario: Second dish
- **WHEN** the caller chose Medium for the first dish and orders a second dish with the same choice
- **THEN** the assistant offers "Medium again?" instead of the whole list
