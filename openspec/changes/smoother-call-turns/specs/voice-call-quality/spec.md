# Spec Delta

## Purpose

Defines how the assistant listens and speaks on a call: how speech is transcribed and when a turn ends, what the
caller hears while the backend works and when they are silent, and how each call's turn latency is measured and shown
to the business.

## ADDED Requirements

### Requirement: Short answers are transcribed reliably
The assistant definition SHALL configure the transcriber explicitly: its model and language, an end-of-speech wait
long enough for one-word answers (300 ms by default), and key terms. Each SHALL be a setting with a documented
default.

#### Scenario: Assistant asks for reliable one-word transcription
- **WHEN** the backend builds an assistant for any tenant
- **THEN** the assistant definition sets the transcriber's model and language, an end-of-speech wait of 300 ms, and
  key terms

### Requirement: Danger words are boosted, and only platform words are key terms
The key terms SHALL include every word on the platform's danger-word list. They SHALL come only from platform data
(the safety rules and platform settings), never from tenant input or tool arguments.

#### Scenario: Danger words are key terms
- **WHEN** the backend builds an assistant
- **THEN** its key terms include every word on the platform's danger-word list, which itself includes "sparks", "gas"
  and "carbon monoxide"

#### Scenario: Tenant text never becomes a key term
- **GIVEN** a tenant's additional instructions contain the word "Zyxwv"
- **WHEN** the backend builds that tenant's assistant
- **THEN** "Zyxwv" is not a key term

### Requirement: The caller hears a deliberate message while a tool runs
Every tool in the assistant definition SHALL define what the assistant says when the tool starts (a short
acknowledgement, or nothing), so that the voice platform's default fillers ("One moment", "Just a sec", …) are never
used. Every tool SHALL also define a message for a slow answer, spoken only if the tool has not answered after a
configured time.

#### Scenario: No default filler
- **WHEN** the backend builds an assistant
- **THEN** every function tool has a start message of its own

#### Scenario: Slow tool is not silent
- **WHEN** the backend builds an assistant
- **THEN** every function tool has a delayed-response message with a delay shorter than the tool's time budget

### Requirement: A silent caller is prompted instead of left in silence
The assistant SHALL ask whether the caller is still there after a configured silence (7.5 s by default), at most a
configured number of times per call (2 by default). The counter SHALL reset when the caller speaks.

#### Scenario: Silence prompt configured
- **WHEN** the backend builds an assistant
- **THEN** it has a customer-silence rule that says "Are you still there?" after 7.5 s, at most twice, reset when
  the caller speaks

### Requirement: Turn-taking settings are explicit and configurable
The assistant definition SHALL state its start-speaking settings: the minimum wait before replying, and the
end-of-turn timing after punctuation, without punctuation, and after a number. Each SHALL be a setting whose default
is the voice platform's documented default. Smart turn detection SHALL be off unless enabled by a setting.

#### Scenario: Defaults sent explicitly
- **WHEN** the backend builds an assistant with no turn-taking settings configured
- **THEN** the assistant definition contains the start-speaking wait and the end-of-turn timings at the voice
  platform's documented defaults, and no smart turn detection

### Requirement: Each call's turn latency is measured and visible
When an end-of-call report carries performance metrics, the system SHALL store them on the call:

- the number of measured turns;
- the average and slowest turn latency;
- the average transcriber, end-of-speech, model and voice latency.

A latency the voice platform reports as not measured SHALL be stored as unknown, not as zero. The call's log line and
the call page in the dashboard SHALL show these numbers. A report without metrics SHALL be stored as before.

#### Scenario: Metrics stored from the report
- **WHEN** the recorded end-of-call report with two turns of 1,892 ms and 944 ms is ingested
- **THEN** the call shows 2 turns, an average turn of 1,418 ms and a slowest turn of 1,892 ms

#### Scenario: Unmeasured latency is not zero
- **WHEN** a report's model and voice latencies are reported as not measured
- **THEN** the call shows them as unknown

#### Scenario: Report without metrics
- **WHEN** an end-of-call report has no performance metrics
- **THEN** the call is stored and shown as before, without latency numbers

### Requirement: An answer that seems cut off is asked for again
The assistant's instructions SHALL tell it to ask the caller to repeat an answer that is empty or seems cut off,
rather than guessing or moving on.

#### Scenario: Prompt rule present
- **WHEN** the backend builds an assistant for any tenant
- **THEN** its instructions include the rule to ask the caller to repeat an answer that seems cut off
