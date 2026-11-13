# Proposal

## Why

The owner's first real order calls (phone-ordering task 6.2, 2026-11-12) placed both orders correctly, but showed two
problems a restaurant would notice at once:

- **Skipped steps.** On one call the assistant placed the order without confirming the callback number, without
  asking the pickup time ("as soon as possible" was assumed) and without offering a text. The server accepted it,
  because today a missing pickup time means "as soon as possible", the caller ID is used silently, and a missing text
  answer means "no".
- **Long menu answers.** Asked "what biryanis do you have?", the assistant read all four with their descriptions in
  one 20-second turn. On the phone, that is too long to follow.

The read-back is already enforced by the server, not left to the prompt, and that worked on every call. These steps
should be enforced the same way.

## What Changes

- **`place_order` needs the caller's answers to three questions**, as it needs the read-back. It is refused, naming
  what to ask, unless it carries:
  - **the pickup time the caller gave**: "asap" or a time. A missing pickup time is no longer read as "asap";
  - **the callback number confirmed**: `callbackConfirmed: true` (the caller said the number they are calling from
    is right), or another `phone` they gave;
  - **the caller's answer about a text**: `textConfirmation` `true` or `false`. Missing is no longer read as "no".

  All missing answers are named in one refusal, so the assistant asks them together rather than one at a time.
  **BREAKING** for the assistant's tool contract only: the new `callbackConfirmed` argument, and `pickup` and
  `textConfirmation` becoming required. The assistant is built per call, so there is nothing to migrate.
- **`review_order` names the next questions**: after the caller agrees, the name, the callback number, the pickup time
  and a text, so the assistant knows the steps before it tries to place.
- **Short menu answers:**
  - **Prompt rule:** when asked what there is, name at most four dishes with their prices, no descriptions, then ask
    whether they would like to hear more or about one of them.
  - **`search_menu`:** returns at most four matches, says how many more there are, and its `say` repeats the rule.
- **Kept as they are:** one order per call, the read-back rule, the tool budget, the alerts, and no caller details in
  logs.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `phone-ordering`: added requirements: the caller is asked the pickup time, the callback number and a text before an
  order is placed, and menu answers are short. The change `phone-ordering` is complete but not archived yet; archive
  it first, so that its spec is the main spec these requirements are added to.

## Impact

- **Application:** `OrderingService.PlaceAsync` (the three answers, checked after the read-back), `OrderingService`
  argument record.
- **API (tools):** `PlaceOrderTool`, `ReviewOrderTool`, `SearchMenuTool`, `ToolArguments` (a text answer that keeps
  "missing" apart from "no").
- **Assistant:** the Vapi tool definition of `place_order` (`VapiAssistantBuilder`), `restaurant-assistant.v1.md`
  (the ordering rules for the questions and short answers).
- **Tests:** ordering tool tests, the whole-call script test, prompt tests, and the Vapi builder test.
- **Docs:** `docs/phone-ordering.md` (the rules table and the call steps).
- **Not changed:** storage, the dashboard, alerts, home services (booking keeps its own text consent rule).
- **Out of scope:** how the restaurant's name is pronounced (waiting for the owner's judgement), the kitchen screen.
