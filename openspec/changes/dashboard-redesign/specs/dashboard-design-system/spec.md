# Spec Delta

## Purpose

Makes every dashboard page look and behave as one product: the same layout, colours, components and accessibility
rules, on a phone as well as a desktop.

## ADDED Requirements

### Requirement: One layout for every signed-in page
Every signed-in page SHALL use the same app shell: navigation to Overview, Calls and Calendar with the current page
marked, the business name, and sign-out. On a narrow screen the navigation SHALL collapse into a menu that can be
opened and closed with the keyboard.

#### Scenario: Current page marked
- **WHEN** the owner is on the call list
- **THEN** "Calls" is marked as the current page for assistive technology (`aria-current="page"`)

#### Scenario: Phone width
- **GIVEN** a screen 390 px wide
- **WHEN** the owner opens any page
- **THEN** nothing needs horizontal scrolling and the navigation is reachable from a menu button

### Requirement: Status is shown the same way everywhere
Outcome, urgency and safety SHALL be shown with the same labelled pills on every page: safety in red, urgent in
amber, booked in green, others neutral. Colour SHALL never be the only signal: each pill has its text.

#### Scenario: Safety call in the list and the detail
- **WHEN** a safety-escalated call appears in the list, the overview and its detail page
- **THEN** each shows the same red "Safety escalation" pill with its text

### Requirement: Pages are accessible
Every page SHALL keep its headings in order, label every control, keep visible focus, and use text and status colours
with at least 4.5:1 contrast on their background. Loading, empty and error states SHALL be announced (status or
alert roles), as today.

#### Scenario: Keyboard only
- **WHEN** the owner uses only the keyboard
- **THEN** every link, button, filter and menu is reachable and shows a visible focus ring

### Requirement: No third-party assets
The dashboard SHALL load no fonts, scripts, icons or styles from third-party servers, and SHALL add no runtime
dependency for its design.

#### Scenario: Build contents
- **WHEN** the dashboard is built
- **THEN** the bundle references no external URLs for fonts, icons or scripts, and the bundle secret scan passes
