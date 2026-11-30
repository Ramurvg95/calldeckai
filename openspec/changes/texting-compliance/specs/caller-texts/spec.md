# Spec Delta

## Purpose

What a text to a caller says and how the caller's consent is asked, so that texts identify the registered sender and
consent given by voice is informed.

## ADDED Requirements

### Requirement: Texts identify the sender
Every text to a caller SHALL start with the business's name followed by "via Calldeck AI:", and SHALL end with
"Reply STOP to opt out." A text SHALL stay within two SMS segments; when it would not, the business's name (or a
booking's address) is shortened, never the sender brand, the order number, total, time or the opt-out.

#### Scenario: Order ready
- **WHEN** the kitchen marks order C-101 of "Hyderabadi House" ready and the caller agreed to texts
- **THEN** the text is "Hyderabadi House via Calldeck AI: your order C-101 is ready for pickup. Reply STOP to opt out."

#### Scenario: Very long business name
- **WHEN** the business's name would make a text longer than two segments
- **THEN** the name is shortened with "..." and the text still contains "via Calldeck AI:" and the opt-out

### Requirement: Informed consent by voice
Before taking an order, a booking or a callback request, the assistant SHALL ask for text consent in these words:
"Would you like a text confirmation? Message and data rates may apply, and you can reply STOP anytime." and SHALL set
consent only on a yes.

#### Scenario: Asking for consent
- **WHEN** the assistant reaches the text-confirmation question
- **THEN** it says the fixed words above, and records consent only if the caller says yes
