# Spec Delta

## Purpose

How the assistant sounds on calls: the platform's voice, sent to the voice platform with every assistant the app
builds, and checked at startup.

## ADDED Requirements

### Requirement: The platform voice is sent with every assistant

The assistant built for each call SHALL carry the configured platform voice (provider, voice id, version, speed). When
no voice is configured, the assistant SHALL carry no voice, so the voice platform's default is used.

#### Scenario: A voice is configured
- **WHEN** `Vapi:Assistant:Voice` names Vapi's `Naina`, version `2`, speed `1.1`, and a call asks for its assistant
- **THEN** the assistant's `voice` is `{ "provider": "vapi", "voiceId": "Naina", "version": "2", "speed": 1.1 }`, for
  restaurants and home services alike

#### Scenario: No voice configured
- **WHEN** `Vapi:Assistant:Voice` has no voice id
- **THEN** the assistant has no `voice`

### Requirement: An invalid voice stops startup

The app SHALL refuse to start when the voice settings are invalid, naming the setting: a provider other than `vapi`, a
voice without a voice id, a version other than `1`, `2` or `latest`, or a speed outside 0.25–2.

#### Scenario: Speed out of range
- **WHEN** `Vapi:Assistant:Voice:Speed` is 3
- **THEN** startup fails with a message naming `Vapi:Assistant:Voice` and the allowed speeds

#### Scenario: Another provider
- **WHEN** `Vapi:Assistant:Voice:Provider` is `azure`
- **THEN** startup fails with a message that only `vapi` is supported
