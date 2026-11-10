# Spec Delta

## Purpose

Lets the owner find calls: by who called, by the problem, and by outcome, urgency, safety and date.

## ADDED Requirements

### Requirement: Calls can be searched
`GET /api/conversations` SHALL accept a search text `q` and return only calls whose caller name, problem
(category or trade) or caller number matches it. Name and problem SHALL match case-insensitively on any part. A
number SHALL match on its digits, so "6295" finds +14023586295. The caller number SHALL stay masked in the results.

#### Scenario: Search by name
- **GIVEN** a call with a callback request from "Ram Patel"
- **WHEN** the owner searches "ram"
- **THEN** that call is listed

#### Scenario: Search by number digits
- **WHEN** the owner searches "6295"
- **THEN** calls from +14023586295 are listed, with the number shown as ***6295

### Requirement: Calls can be filtered
`GET /api/conversations` SHALL accept the filters `outcome`, `urgency`, `safety` (only safety-flagged calls) and a
date range `from` and `to` (dates in the business's time zone, both included), and combine them with each other and
with `q`. An invalid value SHALL be answered with 400.

#### Scenario: Urgent callbacks this week
- **WHEN** the owner filters by outcome "lead captured" and urgency "urgent" for the last 7 days
- **THEN** only urgent callback requests from those days are listed, newest first

#### Scenario: Invalid filter
- **WHEN** a request has `outcome=unknown`
- **THEN** the response is 400 and names the parameter

### Requirement: Filters are kept in the page address
The call list page SHALL keep the search text and filters in its address, so reloading or sharing the address shows
the same filtered list, and SHALL offer a single action to clear them.

#### Scenario: Reload keeps filters
- **GIVEN** the owner filtered by "safety"
- **WHEN** the page is reloaded
- **THEN** the list is still filtered by safety, and the filter is shown as active

### Requirement: Searching stays within a bounded cost
A search or filtered list SHALL read at most a configured number of the tenant's most recent calls per page request
(default 1,000), and SHALL say when older calls were not searched.

#### Scenario: Older calls not searched
- **GIVEN** the tenant has more calls than the search limit
- **WHEN** a search finds fewer results than the page size within the limit
- **THEN** the response says the search stopped at the limit, and the page says so
