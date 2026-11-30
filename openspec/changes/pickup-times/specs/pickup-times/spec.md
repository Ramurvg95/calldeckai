# Spec Delta

## Purpose

How a caller's requested pickup time is understood, and what a refusal tells the caller, so that a possible time
is never refused and limits come only from the app.

## ADDED Requirements

### Requirement: Clock times as callers say them
A requested pickup SHALL be understood in the forms "6:30", "6 30", "630", "6.30", "6:30 PM", "6:30 p.m.", "7 pm"
and "18:30". Without AM or PM, an hour from 1 to 11 whose morning time is before the earliest pickup SHALL mean the
evening.

#### Scenario: Before opening
- **WHEN** at 6:00 PM, with phone orders opening at 6:30 PM and orders ahead allowed, the caller asks for "7 30"
- **THEN** the order is placed for 7:30 PM

### Requirement: Refusals give both limits
When a requested pickup is not possible, the refusal SHALL state the earliest and the latest pickup today and SHALL
tell the assistant to call place_order again with any time the caller names; the assistant SHALL NOT state a limit
the app did not give.

#### Scenario: Too early
- **WHEN** the caller asks for "6:40" and the earliest pickup is 6:50 PM, closing 9:00 PM
- **THEN** the order is not placed, and the assistant is told pickup is possible from 6:50 PM until 9:00 PM
