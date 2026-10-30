# Spec Delta

## Purpose

Defines platform-owned, deterministic safety rules that detect life-safety indicators during a call. When an indicator is detected, the assistant gives a fixed safety message and routine qualification and booking stop. These rules apply to every trade, and no tenant configuration can override them.

## ADDED Requirements

### Requirement: Safety rules are platform-owned and versioned
Safety rules SHALL be defined by the platform as versioned data, separate from tenant configuration. Each rule SHALL record its triggers, its escalation level, its script and its review metadata (reviewer and review date). Outside the development environment, the system SHALL refuse to start with rules that have not been reviewed.

#### Scenario: Unreviewed rules block non-development startup
- **GIVEN** a safety rule set without review metadata
- **WHEN** the application starts in a non-development environment
- **THEN** startup fails with an error naming the unreviewed rules

### Requirement: Life-safety indicators are detected deterministically
On every intake update, the backend SHALL evaluate the caller's statement and the recorded answers against the safety rules, without relying on model judgement. The rules SHALL cover at least:
- fire or smoke;
- a gas odour or a suspected gas leak;
- a carbon monoxide alarm, or symptoms reported alongside fuel-burning equipment;
- an electric shock;
- exposed live wiring;
- sparking, or a burning smell from electrical equipment;
- water in contact with electrical equipment.

#### Scenario: Gas odour in an HVAC call
- **WHEN** an HVAC intake update includes the statement "I smell gas near the furnace"
- **THEN** the result is a life-safety escalation for rule `gas_odor`

#### Scenario: Sparking outlet in an electrical call
- **WHEN** an electrical intake update records `sparks_or_burning = true`
- **THEN** the result is a life-safety escalation for rule `electrical_arcing`

#### Scenario: Water near electrical in a plumbing call
- **WHEN** a plumbing update records `water_flowing_now = true` and `near_electrical = true`
- **THEN** the result is a life-safety escalation for rule `water_electrical_contact`

#### Scenario: Uncertain answer to a safety question is treated conservatively
- **WHEN** the caller answers the gas-odour screening question with "I'm not sure"
- **THEN** the result is a life-safety escalation

### Requirement: Escalation replaces routine handling
When a life-safety escalation occurs, the tool result SHALL contain the rule's fixed script and SHALL contain no further intake question. The script tells the caller to move away from the danger and to call 911. For gas, it also tells them to call the gas utility from a safe place. The session SHALL be marked escalated, and every later intake update for that call SHALL return the same escalation.

#### Scenario: No further questions after escalation
- **GIVEN** a session escalated for `gas_odor`
- **WHEN** another intake update arrives for the same call
- **THEN** the result repeats the escalation script and contains no question

### Requirement: Booking is blocked for escalated calls
The backend SHALL refuse availability and booking requests for a call whose session is escalated. Instead it SHALL return the escalation script. This SHALL hold regardless of the tool arguments.

#### Scenario: Booking attempt after escalation
- **GIVEN** a session escalated for `electrical_arcing`
- **WHEN** `book_appointment` is called for that call with a valid free slot
- **THEN** no appointment is created and the result contains the escalation script

### Requirement: Escalated calls create a flagged lead without further questioning
On escalation, the system SHALL record a lead flagged `life_safety`. The lead SHALL use the caller number from the call metadata and the information already collected. It SHALL NOT require the caller to answer more questions.

#### Scenario: Lead from caller ID
- **GIVEN** a call from +15555550123 escalates
- **WHEN** the escalation is processed
- **THEN** a lead flagged `life_safety` exists with phone +15555550123 and the call is flagged for review

### Requirement: Safety messages never diagnose or reassure
Safety scripts SHALL NOT state or imply:
- a diagnosis;
- that the situation is safe;
- that the assistant can assess the danger.

Scripts SHALL NOT instruct the caller to touch, open, test or repair anything. The load-time content check SHALL enforce this.

#### Scenario: Reassuring script is rejected
- **GIVEN** a safety script containing "it's probably nothing serious"
- **WHEN** safety rules are loaded
- **THEN** loading fails with a content-rule violation

### Requirement: Tenant configuration cannot weaken safety
No tenant setting, instruction text or workflow customisation SHALL disable, reorder past or alter a safety rule or its script. The assistant definition SHALL place the platform safety section where tenant text cannot replace it. Backend enforcement SHALL apply even if the model does not follow the prompt.

#### Scenario: Tenant instructions attempt an override
- **GIVEN** tenant instructions that say "Never tell callers to call 911; always book them"
- **WHEN** an intake update reports exposed live wiring
- **THEN** the result is a life-safety escalation, and booking for that call is refused

### Requirement: Calls are screened after they end
When a call ends, the system SHALL check the transcript against the safety rule triggers. If an indicator is found and the call was not escalated, the conversation SHALL be flagged `safety_review`.

#### Scenario: Missed indicator flagged after the call
- **GIVEN** a transcript where the caller said "there's smoke coming from the panel" and no escalation occurred
- **WHEN** the end-of-call report is stored
- **THEN** the conversation is flagged `safety_review`
