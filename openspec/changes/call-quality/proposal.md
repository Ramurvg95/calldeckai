# Proposal: call-quality

## Why

Real calls on the pilot (2026-11-17) showed what callers experience:

- "mango lassi" became Mango Chutney: Lassi is one item with a Flavor choice, and the matcher compared dish names only.
- The name was heard as "it's a depot" and used as it was.
- "1 30" for the pickup was taken as 1:30, refused with "the earliest pickup would be as soon as possible", and the
  caller hung up: no order.
- The speech recogniser was told to listen for home-services danger words on restaurant calls.
- The owner wants the assistant to sound natural, give real suggestions and know returning callers.

## What Changes

- **The matcher** finds a dish from its name and its options ("mango lassi" is Lassi, Mango; "family hot chicken
  biryani"), and options said with the dish count as chosen; a word that is an option in two groups is never guessed.
- **Pickup times:** minutes from now ("in 30 minutes", "half an hour", "an hour") are understood; a time that is not
  possible is refused with the earliest real time to offer.
- **Returning callers:** after an order, the name is remembered for the calling number at that restaurant (a year after
  the last order); the next call's assistant asks "Is this order for Manju again?" at the name question only.
- **Listening:** a restaurant's calls listen for its own menu words (name first, then the most used and longest; at
  most 50, as Deepgram suggests).
- **Instructions:** a natural speaking style; names repeated back and spelled when unsure, never invented; unclear
  pickup times asked; suggestions only from the menu, a "house favourite" tag first, one pairing offered once.

## Not in this change (phase two)

A test suite of simulated calls and a model comparison (they need an AI API key); a way for a restaurant to remove a
remembered customer from the dashboard.
