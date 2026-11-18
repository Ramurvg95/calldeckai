# Spec Delta

## Purpose

How a call opens: the business decides whether its first words announce an AI assistant; the assistant is honest
when asked either way.

## ADDED Requirements

### Requirement: The business chooses whether the greeting announces an AI

With the announcement on (the default), the first words SHALL say the caller has reached an AI assistant; with it off,
they SHALL be the business's greeting as written. In both, the assistant SHALL say it is an AI assistant when asked
and SHALL never claim to be a person.

#### Scenario: Announcement off
- **WHEN** Hyderabad House switches the announcement off with the greeting "Thanks for calling Hyderabad House!"
- **THEN** callers hear "Thanks for calling Hyderabad House!", and a caller who asks "am I talking to a person?" hears that
  it is an AI assistant

#### Scenario: An older profile
- **WHEN** a profile saved before the setting is read
- **THEN** its greeting still announces the AI assistant
