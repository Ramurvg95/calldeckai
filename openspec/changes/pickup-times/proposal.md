# Proposal

## Why

A real test call on 2026-11-30 (3:03 PM, before Hyderabadi House's 5:30 PM opening, orders ahead on) ended with no
order. The caller asked for "6 30"; the app read it as 6:30 AM, before the earliest pickup (5:50 PM), and refused.
After that the assistant never asked the app again: it told the caller "latest 6 PM", then "8:45 PM", then "5:50 PM
or earlier", none of them from the app.

## What Changes

- Clock times are read as callers say them and transcribers write them ("6:30", "6 30", "630", "6.30", "6:30 p.m.",
  "7 pm", "18:30"). Without AM/PM, an hour 1-11 whose morning time is before the earliest pickup means the evening.
- A refused pickup states both limits from the app ("possible from 5:50 PM until 9:00 PM") and tells the assistant
  to call `place_order` again with any time the caller names.
- The restaurant prompt: ask the tool again for every new time; never state a limit the tool did not just give.

## Capabilities

### New Capabilities
- `pickup-times`: how a requested pickup time is understood and how a refusal is worded.

### Modified Capabilities

## Impact

`OrderingService` (`ClockTime`, `LatestPickup`, the refusal), the restaurant prompt, tests. Deploy: the pilot,
owner-approved.

## Out of scope

- Pickup on another day. The transcriber's "Manju" heard as "manchur" (the name rule already asks to spell).
