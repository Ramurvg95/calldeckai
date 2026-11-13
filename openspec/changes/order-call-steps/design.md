# Design

## Context

See proposal.md for why. The current behaviour, from the code:

- **`PlaceOrderTool`** reads `name`, `phone` (else the caller ID), `pickup`, `callerAgreed` and `textConfirmation`. It
  passes them to `OrderingService.PlaceAsync`.
- **Pickup:** `PickupTime` treats a blank or missing `pickup` as "asap".
- **Text consent:** `ToolArguments.TextConsent` returns `true` only for a JSON `true`. Missing and `false` are the same
  "no". That is right for bookings (caller-confirmations T3), but it cannot tell "asked, said no" from "never asked".
- **Checks in `PlaceAsync`**, in order:
  1. accepting orders;
  2. already placed;
  3. not empty;
  4. reviewed;
  5. agreed;
  6. name;
  7. phone;
  8. limits;
  9. sold out since the read-back;
  10. the pickup time.
- **Menu search:** `SearchMenuTool` returns up to 5 matches (`MenuMatcher.Search`, limit 5), with choices, and the
  `say` "Describe the matches briefly". On the real call it found the four biryanis. The assistant then read them with
  the descriptions from its prompt's menu listing.

## Goals / Non-Goals

**Goals:**
- The server refuses to place an order until the caller has been asked the pickup time, the callback number and the
  text question. It refuses in the same style as the read-back.
- Menu answers short enough to follow on the phone.

**Non-Goals:**
- **Proving that the assistant really asked.** The server sees only the arguments. See Risks.
- **Bookings and callbacks** (home services) keep their text consent rule.
- **The prompt's menu listing:** it keeps its descriptions, which the assistant needs when the caller asks about a dish.

## Decisions

### S1. Three explicit answers on `place_order`

| Answer | Argument | Missing means |
|---|---|---|
| Pickup time | `pickup`: "asap" or a time, as today | refused: "ask when they would like to pick it up" |
| Callback number | `callbackConfirmed: true`, or `phone` (another number) | refused: "ask whether the number they are calling from is the best one" |
| Text | `textConfirmation`: `true` or `false` | refused: "ask whether they would like a text confirmation" |

- **In the schema too:** the Vapi tool definition marks `pickup` and `textConfirmation` as required, and adds
  `callbackConfirmed`. Models fill required fields far more reliably, and the server check stays the guarantee.
- **The text answer:** a new `ToolArguments.TextAnswer` returns `bool?`: `true`, `false`, or `null` when missing or
  not a boolean. `TextConsent` stays as it is for bookings.
- **No caller ID** (blocked number): `callbackConfirmed` is not enough without a number, so `phone` is needed. The
  existing "Ask for a callback number" refusal already covers it.
- *Alternative considered:* default "asap" and the caller ID, and only make the prompt stricter. Rejected: that is
  exactly what failed on the real call. The prompt already said to ask.

### S2. One refusal names every missing answer

The answer is `{action:"not_placed", reason:"missing_answers", missing:["pickup","callback","text"], say:"Before
placing, ask: …"}`. The `say` lists the questions in a natural order: callback number, then pickup time, then text.

- **Why one refusal:** a refusal per question would cost one tool round trip each (about 2 s per turn, measured in
  task 6.2), and could make the assistant ask, place, ask, place.
- **Where it runs:** after "reviewed", "agreed" and "name", and before the limits and the pickup-time checks. The
  assistant asks the questions only once the order is read back and agreed, as the call flow wants. The pickup check
  (S3) can then still refuse a time the caller gave that is too late.

### S3. Pickup stays checked as today

- **"asap":** now plus the preparation time, rounded up to 5 minutes.
- **A time:** checked against opening hours, preparation time and last orders.
- **Only change:** missing is refused by S2 instead of meaning "asap". `PickupTime` itself keeps treating blank as
  "asap" for any other caller of it. `PlaceAsync` decides earlier.

### S4. `review_order` lists the next questions

Its `say` becomes: "Read readBack word for word and ask if it is correct. When they agree, ask: the name for the
order; whether the number they are calling from is the best callback number; when they would like to pick it up (as
soon as possible or a time today); and whether they would like a text confirmation. Then call place_order with
callerAgreed true and their answers."

### S5. Short menu answers

- **`search_menu`:** returns at most 4 matches, plus `more` (how many further matches there are). Its `say`: "Name at
  most these dishes with their prices, without descriptions. If `more` is above 0, say there are more and offer them.
  Give a dish's description or choices only when asked."
- **The prompt (`restaurant-assistant.v1.md`, ordering rules):** "When the caller asks what you have, name at most
  four dishes with their prices, without descriptions, then ask if they would like more choices or details on one."
  This also covers answers from the prompt's own listing, with no search.
- *Alternative considered:* remove descriptions from the prompt listing. Rejected: the assistant needs them for "what
  is in the meetha?", and the rule is what matters.

### S6. One question at a time (added after the owner's call, task 3.2)

On the real call the four questions asked in one turn were too much. The caller answered three, and the assistant
placed the order while they started the fourth, filling the text answer itself. The read-back answer and the prompt
now ask them **in order, one per turn, waiting for each answer**: name, callback number, pickup time, text. S2 is
unchanged: a refusal still names every missing answer, so a skipped one is still caught. Only the asking changes.

### S7. Requested pickup times rounded up to 5 minutes

"In about an hour" became 9:33 PM on the server, and the assistant rounded it to "9:30" when speaking. A kitchen
quotes times in 5-minute steps, and "as soon as possible" is already rounded up to 5 minutes. A requested time is now
rounded up the same way (9:33 → 9:35), then checked against opening hours and last orders as before. The placed
answer's `say` asks the assistant to say the time exactly as given.

## Risks / Trade-offs

- **[The assistant fills the answers without asking]** It could pass `callbackConfirmed: true` or "asap" without
  having asked. The server cannot hear the call. → Mitigated by:
  - the required fields;
  - the `review_order` steps;
  - the refusal's wording.

  Measured on the owner's next real call (task 3.2). If it still happens, the transcript check after the call can
  flag it, in a later change.
- **[One more turn per order]** The refusal costs a round trip when the assistant forgets. → It happens only when a
  question was skipped, which is exactly when the extra turn is wanted.
- **[Four is arbitrary]** Four names fit about 6–8 seconds of speech. → It is a constant (`MenuSearchLimit`), easy to
  change after real calls.

## Migration Plan

- **Nothing stored changes.** The assistant is built per call, so the next call uses the new tool definition.
- **Rollback:** revert the commit.
- **Order of work:** archive `phone-ordering` first (it is complete), so its spec becomes the main spec these
  requirements are added to.
