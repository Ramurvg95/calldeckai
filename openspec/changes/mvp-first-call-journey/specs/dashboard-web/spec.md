# Spec Delta

## Purpose

Gives a business user a web view of the calls the AI receptionist handled for their business: a list of conversations and the full detail of each, including the structured service summary and safety flags. The dashboard uses only the dashboard API and never holds server secrets.

## ADDED Requirements

### Requirement: Signed-in user sees their conversation list
The dashboard SHALL show the current tenant's conversations. Each row SHALL show:
- the start time, in the business's local time;
- the masked caller number;
- the duration;
- the trade;
- the urgency;
- the outcome.

Safety-escalated and safety-review conversations SHALL be visually distinct from the others. The list SHALL show distinct loading, empty and error states.

#### Scenario: Conversations exist
- **GIVEN** the API returns three conversations
- **WHEN** the conversations page loads
- **THEN** three rows are shown, newest first

#### Scenario: Safety flag is highlighted
- **GIVEN** one returned conversation has outcome `safety_escalated`
- **WHEN** the page loads
- **THEN** that row shows a safety indicator with a text label (not colour alone)

#### Scenario: No conversations
- **GIVEN** the API returns an empty list
- **WHEN** the page loads
- **THEN** an empty-state message is shown instead of a table

#### Scenario: API error
- **GIVEN** the API returns 500
- **WHEN** the page loads
- **THEN** an error message with a retry action is shown

### Requirement: User can open a conversation's detail
Selecting a conversation SHALL show its detail:
- the intake summary, labelled "customer-reported";
- the transcript turns, labelled by speaker;
- the outcome and any safety flags;
- any linked appointment or lead.

#### Scenario: Open detail
- **WHEN** the user selects a conversation
- **THEN** the intake summary, transcript and outcome are displayed

#### Scenario: Conversation not found
- **GIVEN** the API returns 404 for the selected id
- **WHEN** the detail page loads
- **THEN** a not-found message is shown

### Requirement: Unauthenticated users are sent to sign-in
The dashboard SHALL NOT render tenant data without a valid session. It SHALL redirect to sign-in whenever the API responds with 401.

#### Scenario: Expired session
- **GIVEN** the API responds with 401
- **WHEN** any dashboard page requests data
- **THEN** the user is redirected to sign-in

### Requirement: Frontend holds no server secrets
The built frontend bundle SHALL NOT contain database credentials, voice-platform secrets or provider API keys. Its only configuration SHALL be the API base URL and public identity-provider settings.

#### Scenario: Bundle scan
- **WHEN** the production bundle is built
- **THEN** a scan of the output for configured secret values and known secret key patterns finds no matches
