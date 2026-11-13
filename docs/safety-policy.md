# Safety policy

How the AI receptionist handles calls that may involve danger to life. The rules are owned by the platform. **No
tenant setting, instruction or workflow change can disable, reorder or alter them** (call-safety spec, ADR 0016).

> **Status: reviewed 2026-11-13** by the owner together with a licensed professional; all seven scripts were approved
> as written (deploy-aws-pilot task 0.1). Each rule records the review in `workflows/safety-rules.v1.json`
> (`review.reviewedBy`, `review.reviewedOn`). Any later change to a script or trigger needs a new review before it is
> deployed: outside Development the application refuses to start while a rule lacks review metadata.

## What the assistant does and does not do

- It **does** recognise likely danger from what the caller says and answers, read a fixed safety script, stop asking
  routine questions, refuse to book, and flag the call for the business to follow up.
- It **does not** diagnose, judge how dangerous something is, tell anyone they are safe, or tell the caller to open,
  touch, test, reset or repair anything.

## The rules

Source of truth: [`workflows/safety-rules.v1.json`](../workflows/safety-rules.v1.json). Phrases are matched in what
the caller says, case-insensitively, on whole words. Answer triggers use the answers recorded during intake;
**an "I'm not sure" answer to a safety question counts as a yes.**

| Rule | Fires on (summary) | Script read to the caller |
|---|---|---|
| `gas_odor` | "smell gas", "rotten egg", "gas leak", "hissing" …; `gas_odor` yes or unsure; `odor_type` = rotten egg | If you smell gas, leave the building now with everyone inside. Do not use light switches, phones, or anything electrical while you are inside. Once you are outside and away from the building, call 911 or your gas utility's emergency line. |
| `carbon_monoxide` | "carbon monoxide", "CO alarm" …; a symptom (headache, dizziness, nausea …) **and** a fuel-burning appliance (furnace, boiler, water heater, gas …) in the same statement; `co_alarm` yes or unsure | Get everyone, including pets, out into fresh air now, and call 911 from outside. Do not go back inside until emergency responders tell you that you can. |
| `fire_smoke` | "fire", "flames", "smoke", "smoking" | Get everyone out of the building now and call 911 from outside. Do not go back in. |
| `electric_shock` | "shocked", "electric shock", "electrocuted", "zapped" … | If someone has been shocked or hurt, call 911 now. Stay clear of the person if they may still be in contact with the electrical source. |
| `exposed_live_wiring` | "exposed wires", "live wire", "hanging wires" …; `exposed_wiring` yes or unsure | Stay away from the exposed wiring and keep everyone else away from it. If there are sparks, smoke, or anyone is hurt, call 911 now. |
| `electrical_arcing` | "sparks", "burning smell", "melting", "scorch marks" …; `sparks_or_burning` yes or unsure; `odor_type` = burning | Stay away from it and keep everyone else away. If there is smoke, heat, or flames, leave the building and call 911 from outside. |
| `water_electrical_contact` | "water in the panel", "water in the outlet" …; `water_flowing_now` **and** `near_electrical` (each yes or unsure) | Stay out of the water near the electrical equipment and keep everyone else away from it. If anyone is in danger, call 911 now. |

**Wording note for the reviewer:** the design's draft shock script said "Don't touch the person …". The content
check rejects the word "touch" in any script, even in a warning, so the draft now says "Stay clear of the person …".
Please confirm that wording, or decide whether the check should allow negated instructions.

## Checks applied when the file loads

The application will not start if any of these fail:

- Every script mentions 911 and contains no instruction to open, touch, test, reset, repair or fix anything.
- No script reassures ("probably nothing", "nothing serious", "don't worry", "you're safe" …) or diagnoses
  ("it sounds like", "most likely", "the problem is", "I can tell" …).
- Every rule has at least one trigger and an existing script; ids are unique; no script is unused.
- Phrases are plain lowercase words, never regular expressions.
- Answer triggers use only questions that every trade defining them marks `safetyRelevant`, which tenants can never
  remove or change.
- **Outside Development:** every rule has `review.reviewedBy` and `review.reviewedOn`.

## Where it is enforced (all in the backend, never by the prompt alone)

1. Every `intake_update` screens the statement and answers, even if storage is down (task 4.5).
2. `check_availability` and `book_appointment` refuse once the call is escalated (task 5.4).
3. On escalation a lead flagged `life_safety` is created from the caller ID, and the assistant is told to read the
   script and end the call (task 7.4).
4. After the call the transcript is screened again; missed indicators flag the conversation `safety_review` (task 8.1).

## Known limitations

- Phrase matching can **miss** danger described in unusual words, and can **over-trigger** on harmless sentences
  ("my smoke alarm needs a battery"). Over-triggering is the deliberate choice: a false alarm costs a callback, a
  missed one could cost a life. The post-call rescan and dashboard flags catch some misses for human follow-up.
- Urgent and safety calls appear only in the dashboard in the MVP. **Real-time alerts to the business must be added
  before a real pilot** (design risks).
- The assistant is not an emergency service, and the scripts always send the caller to 911.

## How to record the review (task 3.6)

1. Read this page and every script in `workflows/safety-rules.v1.json`, ideally with a licensed plumber, HVAC
   technician and electrician, or a local fire-safety contact.
2. Change any wording that needs it. The load checks above still apply.
3. For each rule, fill in its review metadata, for example:

   ```json
   "review": { "reviewedBy": "Jane Owner with A. Smith, licensed electrician #12345", "reviewedOn": "2026-11-15" }
   ```

4. Check that the app now starts outside Development:

   ```powershell
   $env:ASPNETCORE_ENVIRONMENT = "Staging"; dotnet run --no-launch-profile --project src/DispatchAi.Api --urls http://127.0.0.1:5099
   ```

5. Any later change to a rule or script needs a new review: update its `reviewedBy` and `reviewedOn`.
