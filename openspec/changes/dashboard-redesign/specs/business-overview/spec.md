# Spec Delta

## Purpose

Gives the business owner, on one page, what happened on today's and the last week's calls and which calls need them.

## ADDED Requirements

### Requirement: The overview shows the period's headline figures
`GET /api/overview` SHALL return, for today and for the last 7 days (each in the business's time zone, today
included), the number of calls, calls booked, callback requests, safety escalations, abandoned calls and
after-hours calls, and the average reply time over calls with measured timing. It SHALL count only the current
tenant's calls. A call is after-hours when it started outside the business's opening hours.

#### Scenario: Figures for a mixed week
- **GIVEN** in the last 7 days the business had 3 booked calls, 2 callback requests, 1 safety escalation and 1
  abandoned call, 2 of them on a Sunday when it is closed
- **WHEN** the owner opens the overview
- **THEN** the week shows 7 calls, 3 booked, 2 callback requests, 1 safety escalation, 1 abandoned and 2 after-hours

#### Scenario: Average reply time
- **GIVEN** two calls this week with average reply times of 2.0 s and 3.0 s, and one call without timing
- **WHEN** the owner opens the overview
- **THEN** the average reply time shows 2.5 s

#### Scenario: Another tenant's calls are never counted
- **GIVEN** tenant B had 5 calls today
- **WHEN** tenant A's owner opens the overview
- **THEN** none of tenant B's calls are counted or listed

### Requirement: The overview shows calls per day
The overview SHALL show the number of calls for each of the last 7 days, in the business's time zone, including days
without calls.

#### Scenario: A quiet day
- **GIVEN** no calls yesterday
- **WHEN** the owner opens the overview
- **THEN** yesterday shows 0 calls

### Requirement: The overview lists the calls that need follow-up
The overview SHALL list, newest first and at most 10, the last 7 days' calls that need the owner: safety
escalations, callback requests, transfers that were not answered or failed, and calls with an alert email that was
not sent. Each entry SHALL say why it is listed and link to the call.

#### Scenario: Callback request listed
- **GIVEN** a call today ended with a callback request from "Ram"
- **WHEN** the owner opens the overview
- **THEN** the follow-up list shows the call with "Callback requested", Ram's name and a link to the call

#### Scenario: Booked call not listed
- **GIVEN** a call was booked and its alert email was sent
- **WHEN** the owner opens the overview
- **THEN** that call is not in the follow-up list

### Requirement: The overview has a useful empty state
For a business without calls in the last 7 days, the overview SHALL say so and tell the owner how calls will appear,
instead of empty charts.

#### Scenario: New business
- **GIVEN** a business with no calls yet
- **WHEN** the owner opens the overview
- **THEN** the page says there are no calls yet and shows the business's phone number to test with, if known
