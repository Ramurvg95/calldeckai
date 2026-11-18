# Proposal: natural-greeting

## Why

Every call opened with "Hi, you've reached the AI assistant for Hyderabadi House." in front of the restaurant's own
greeting (added when a greeting does not say it is an AI). The owner found it robotic and doubled, and chose
(2026-11-18) a natural opening: only the greeting the business writes. The assistant still says it is an AI when asked
and never claims to be a person.

## What Changes

- A per-business setting, **Say it is an AI assistant at the start of calls** (`announceAi`), on by default and for
  profiles saved before it, so other businesses are unchanged. Off: the first words are the greeting as written (or
  "Thanks for calling {name}. How can I help?" when it is empty).
- The prompts keep "If the caller asks whether you are a person or a bot, say that you are an AI assistant."
- The settings page shows the switch under the greeting, and its preview follows it.

## Impact

`BusinessProfile.AnnounceAi`, `BusinessSettings`, `AssistantPromptBuilder.SpokenGreeting`, the settings form and page.
Disclosure rules for phone calls vary by US state; the owner checks them for each restaurant.
