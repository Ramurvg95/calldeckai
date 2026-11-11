# Spec Delta

## Purpose

Lets a business change its own settings from the dashboard (details, hours, service area, services, what the assistant
may say, alerts and transfers) safely: validated, never losing another person's change, and clear about when a
change takes effect.

## ADDED Requirements

### Requirement: A member can view the business's settings
`GET /api/settings` SHALL return the current tenant's editable settings, their version, when they were last saved and
by whom, and the greeting exactly as callers hear it. It SHALL require a signed-in member of the business, and SHALL
never return another tenant's settings.

#### Scenario: Settings shown
- **WHEN** a member of tenant A opens the settings
- **THEN** tenant A's settings, their version and the greeting callers hear are returned

#### Scenario: Greeting preview includes the AI disclosure
- **GIVEN** the greeting is "Thanks for calling. How can I help?"
- **WHEN** the settings are opened
- **THEN** the preview starts with the AI disclosure for the business, as the assistant says it

#### Scenario: Another tenant's settings are never returned
- **GIVEN** a user who is a member of tenant A only
- **WHEN** they request the settings, with any tenant id in the query string
- **THEN** only tenant A's settings are returned

### Requirement: Settings are saved whole, validated as today
`PUT /api/settings` SHALL save all settings at once if they pass the business-profile validation, and SHALL otherwise
answer 400 with every error by field, storing nothing.

#### Scenario: Valid change saved
- **WHEN** a member changes the opening hours and saves
- **THEN** the new hours are stored, the version increases, and "last saved" names that member and the time

#### Scenario: Invalid change refused by field
- **WHEN** a member saves a notification address "owner(at)example" and a transfer number "555-0199"
- **THEN** the response is 400 with errors for `notificationEmails` and `transferNumber`, and nothing is stored

### Requirement: A save never overwrites a newer change
A save SHALL name the version it was based on. If the settings were saved since, the save SHALL be refused with 409
and the current settings, and nothing SHALL be stored. Concurrent saves of the same version SHALL result in exactly
one success.

#### Scenario: Someone else saved first
- **GIVEN** two members opened version 3
- **WHEN** the first saves (version 4) and then the second saves
- **THEN** the second save is refused with 409 and version 4's settings, and the first member's change is kept

### Requirement: Changes are logged without their values
Every saved change SHALL be logged with the tenant, the member, the new version and the names of the fields changed,
never the values (names, numbers and addresses are business or personal data).

#### Scenario: Log line
- **WHEN** a member changes the notification addresses and the transfer number
- **THEN** the log names `notificationEmails` and `transferNumber` and the member, and contains neither the addresses
  nor the number

### Requirement: The settings page edits every section and saves once
The settings page SHALL edit, in sections, the business details, opening hours (closed, or one or more intervals per
day), service area, services offered, what the assistant may say, alert addresses and transfers. It SHALL save them
with one action, offer to discard unsaved changes, show each validation error next to its field, warn before leaving
with unsaved changes, and say that changes apply from the next call.

#### Scenario: Error shown at its field
- **WHEN** the owner enters an invalid alert address and saves
- **THEN** the message appears next to the alert addresses, and the other sections keep their edits

#### Scenario: Conflict shown
- **WHEN** a save is refused because someone else saved first
- **THEN** the page says so, names who saved and when, and offers to load their version

#### Scenario: Discard
- **WHEN** the owner changes the greeting and chooses "Discard"
- **THEN** the page shows the saved settings again
