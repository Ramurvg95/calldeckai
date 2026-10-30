# Spec Delta

## Purpose

Defines the data-driven intake workflows for each trade (plumbing, HVAC, electrical, and future trades), how tenants configure them, and how the backend chooses the single next question during a call. The result is a structured, customer-reported service summary for the technician.

## ADDED Requirements

### Requirement: Trade workflows are versioned data definitions
Each supported trade SHALL be described by a versioned workflow definition. A definition contains:
- problem categories;
- each category's initial questions and conditional follow-up questions, with answer types and required or optional flags;
- urgency rules;
- lead requirements and booking requirements;
- handoff behaviour;
- the fields of the summary.

Definitions SHALL be validated when they are loaded. An invalid definition SHALL prevent startup.

#### Scenario: Definition with a dangling condition is rejected
- **GIVEN** an HVAC definition whose follow-up depends on unknown question `system_type_x`
- **WHEN** definitions are loaded
- **THEN** loading fails with an error naming the trade, category and question

#### Scenario: New trade added without orchestration code changes
- **GIVEN** a test-only definition for trade `test-trade` placed in the definitions folder
- **WHEN** the intake engine runs a session for `test-trade`
- **THEN** it asks that definition's questions with no changes to engine or webhook code

### Requirement: Each supported trade has its own categories
The platform SHALL ship a separate definition for each of plumbing, HVAC and electrical. Each definition SHALL have its own problem categories and questions. A session SHALL use only the categories of the selected trade.

#### Scenario: Plumbing categories
- **WHEN** the plumbing definition is loaded
- **THEN** it contains these categories:
  - active leak;
  - clogged drain;
  - low or no water pressure;
  - water heater;
  - fixture (toilet, sink or faucet);
  - pipe damage;
  - sewer.

#### Scenario: HVAC categories
- **WHEN** the HVAC definition is loaded
- **THEN** it contains these categories:
  - not cooling;
  - not heating;
  - system not starting;
  - unusual noise or odour;
  - airflow;
  - thermostat symptoms;
  - intermittent operation.

#### Scenario: Electrical categories
- **WHEN** the electrical definition is loaded
- **THEN** it contains these categories:
  - breaker repeatedly tripping;
  - flickering lights;
  - dead outlets;
  - partial or total power loss;
  - overheating equipment;
  - sparks or burning smell;
  - suspected wiring issue.

#### Scenario: Plumbing call uses plumbing categories only
- **GIVEN** a tenant with only plumbing enabled
- **WHEN** an intake session starts
- **THEN** only plumbing categories are eligible for selection

### Requirement: Category selection is limited to the tenant's enabled offerings
The engine SHALL select a trade and category only from those the tenant has enabled. A request for a trade or category the tenant does not offer SHALL produce a "not offered" result, and SHALL NOT start intake for that request.

#### Scenario: Electrical request to a plumbing-only business
- **GIVEN** a tenant with only plumbing enabled
- **WHEN** the caller's issue is classified as electrical `flickering_lights`
- **THEN** the result states the business does not offer that service and no electrical questions are asked

#### Scenario: Multi-trade business asks which trade
- **GIVEN** a tenant with plumbing and HVAC enabled and no trade identified yet
- **WHEN** the session asks for the next step
- **THEN** the single next question asks the caller to describe the problem so the trade can be identified

### Requirement: Exactly one next question per turn
Each intake update SHALL return at most one question to ask next. The question SHALL be the first unanswered question that is applicable, in definition order. A question is applicable when its conditions are met by the answers recorded so far.

#### Scenario: Single question returned
- **GIVEN** a plumbing `active_leak` session with no answers
- **WHEN** an intake update is processed
- **THEN** exactly one question is returned

### Requirement: Plumbing follow-ups depend on leak details
For a plumbing leak, the engine SHALL ask where the leak is occurring and whether water is actively flowing before it moves to booking. It SHALL ask whether the water is near electrical outlets, appliances or the panel only when water is actively flowing.

#### Scenario: Active flow triggers the electrical-proximity follow-up
- **GIVEN** `leak_location = ceiling` and `water_flowing_now = true`
- **WHEN** the next question is requested
- **THEN** the question is `near_electrical`

#### Scenario: Slow drip skips the electrical-proximity follow-up
- **GIVEN** `leak_location = under_sink` and `water_flowing_now = false`
- **WHEN** the next question is requested
- **THEN** `near_electrical` is not asked

### Requirement: HVAC follow-ups depend on heating or cooling
For HVAC, the engine SHALL establish whether the issue concerns heating or cooling and whether the equipment is running. It SHALL then select the follow-up questions for that branch.

#### Scenario: Cooling branch
- **GIVEN** `mode = cooling` and `equipment_running = true`
- **WHEN** the next question is requested
- **THEN** the question concerns whether the air from the vents is warm or cool, and no furnace or pilot question is asked

#### Scenario: Heating branch with gas equipment
- **GIVEN** `mode = heating` and `fuel = gas`
- **WHEN** the next question is requested
- **THEN** the gas-odour screening question is asked before any other heating follow-up

### Requirement: Electrical questions ask only about observable symptoms
Electrical definitions SHALL ask only about symptoms the caller can observe. They SHALL ask about breaker behaviour only when it is relevant to the category. No definition SHALL instruct the caller to open panels, touch wiring, test circuits, reset equipment or attempt any repair. The load-time content check SHALL reject such instructions.

#### Scenario: Flicker scope question
- **GIVEN** an electrical `flickering_lights` session
- **WHEN** the first question is requested
- **THEN** it asks whether the flickering affects one room or the whole home

#### Scenario: Breaker question only when relevant
- **GIVEN** an electrical `dead_outlets` session with `scope = single_outlet`
- **WHEN** the next questions are requested
- **THEN** the breaker question is asked only after the caller reports that other outlets on the same wall or room are also dead

#### Scenario: Unsafe instruction in a definition is rejected
- **GIVEN** an electrical definition whose question text says "open your panel and reset the breaker"
- **WHEN** definitions are loaded
- **THEN** loading fails with a content-rule violation

### Requirement: Answered questions are not asked again
The engine SHALL record answers to any known question at any point in the session, including information the caller volunteered before being asked. It SHALL NOT return a question that already has a recorded answer.

#### Scenario: Volunteered answer skips the question
- **GIVEN** the caller's first statement is recorded with answers `leak_location = ceiling` and `water_flowing_now = true`
- **WHEN** the next question is requested
- **THEN** neither `leak_location` nor `water_flowing_now` is returned

### Requirement: Uncertain and contradictory answers are handled explicitly
An answer MAY be marked uncertain. An uncertain required answer SHALL satisfy the requirement, SHALL be marked uncertain in the summary, and SHALL NOT be asked more than once. When a new answer conflicts with a recorded answer to the same question, the engine SHALL return a clarification request that names both values, and SHALL NOT silently overwrite the recorded answer.

#### Scenario: Contradiction triggers clarification
- **GIVEN** `water_flowing_now = false` is recorded
- **WHEN** an update submits `water_flowing_now = true`
- **THEN** the result is a clarification request for `water_flowing_now` mentioning both values

#### Scenario: Unsure answer accepted once
- **GIVEN** the caller answers `started_when` with "not sure"
- **WHEN** the next question is requested
- **THEN** `started_when` is recorded as uncertain and is not asked again

### Requirement: Urgency is classified by definition rules
Each session SHALL be classified by evaluating its category's ordered urgency rules against the recorded answers. The classification SHALL be one of `urgent`, `soon` or `routine`. Rules SHALL be evaluated deterministically, and the first match SHALL win.

#### Scenario: Active leak is urgent
- **GIVEN** plumbing `active_leak` with `water_flowing_now = true`
- **WHEN** urgency is evaluated
- **THEN** urgency is `urgent`

#### Scenario: Dripping faucet is routine
- **GIVEN** plumbing `fixture` with `symptom = dripping_faucet`
- **WHEN** urgency is evaluated
- **THEN** urgency is `routine`

### Requirement: Intake completion determines the next action
When every applicable required question is answered, the engine SHALL return `complete` with exactly one next action, taken from the category's booking policy after tenant configuration is applied:
- `offer_booking`;
- `capture_lead`;
- `handoff` (a callback request).

#### Scenario: Lead-only category
- **GIVEN** a tenant has set HVAC `unusual_noise_odor` to lead only
- **WHEN** intake for that category completes
- **THEN** the next action is `capture_lead`

### Requirement: Structured service summary separates reports from diagnosis
Each session SHALL produce a structured summary. It SHALL contain:
- trade, category, urgency and safety flags;
- every answer, with its uncertainty marker;
- unanswered optional items.

It SHALL also include a concise technician summary generated from those fields. All symptom content SHALL be labelled as customer-reported, and the summary SHALL contain no diagnosis field.

#### Scenario: Summary labels customer reports
- **WHEN** a completed plumbing session's summary is produced
- **THEN** the technician summary begins "Customer reports" and contains no field named or describing a diagnosis

### Requirement: Tenants customise workflows within platform limits
A tenant MAY do any of the following:
- disable categories;
- change a category's booking policy;
- add booking-requirement questions, limited in length and number.

A tenant SHALL NOT remove or change platform-required questions, safety screening questions or safety rules. A tenant's configuration SHALL apply only to that tenant's sessions.

#### Scenario: Tenant cannot remove a safety question
- **WHEN** a tenant configuration attempts to disable the `gas_odor` screening question
- **THEN** the configuration is rejected with a validation error

#### Scenario: Tenant-specific booking requirement
- **GIVEN** tenant A adds the required question "Is there a gate code?" and tenant B does not
- **WHEN** plumbing intake runs for tenant A and then for tenant B
- **THEN** the question is asked in tenant A's session only

### Requirement: Intake state is stored per call and safe under concurrent updates
Intake state SHALL be stored per conversation within the tenant. If two updates for the same session are applied concurrently, neither SHALL lose the other's answers.

#### Scenario: Concurrent updates
- **GIVEN** two intake updates for the same call arrive concurrently with different answered questions
- **WHEN** both are processed
- **THEN** the stored session contains both answers
