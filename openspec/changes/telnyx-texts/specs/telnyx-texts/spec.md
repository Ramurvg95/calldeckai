# Spec Delta

## Purpose

Sending the caller's texts through Telnyx, as an alternative to Twilio chosen by a setting.

## ADDED Requirements

### Requirement: Texts can be sent through Telnyx

With `Messaging:Sender` set to `telnyx`, the system SHALL send each text through Telnyx's Messages API v2 from the
configured number, and SHALL treat only a STOP block (`40300` with a STOP or block-rule message) as an opt-out.

#### Scenario: A customer who replied STOP
- **WHEN** Telnyx answers a send with `40300` "Blocked due to STOP message"
- **THEN** the text is recorded as opted out and the number is never texted again

#### Scenario: The legacy meaning of 40300
- **WHEN** Telnyx answers `40300` "Number not assigned to messaging profile"
- **THEN** the text is recorded as refused, and the customer is not marked as opted out
