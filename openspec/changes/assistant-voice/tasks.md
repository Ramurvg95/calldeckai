# Tasks

Each task leaves `dotnet build` (0 warnings) and `dotnet test` green. Each behaviour's test is shown to fail with the
code broken on purpose, then the code restored.

## 1. The voice

- [x] 1.1 Add `VapiVoiceOptions` (`Vapi:Assistant:Voice`: Provider `vapi`, VoiceId, Version, Speed), its startup
  checks in `VapiVoiceSettings.Validate`, the `voice` object in `VapiAssistantBuilder.Build` when a voice id is set,
  and the platform default (Naina, version 2, speed 1.1) in `appsettings.json`. Verify: unit tests for the scenarios
  "A voice is configured" (restaurant and home services), "No voice configured", "Speed out of range", "Another
  provider", a missing voice id and an unknown version; the shipped settings start and send Naina; break proofs.
  - *2026-11-17, done:* unit tests for every scenario and limit (937 unit, 1,638 in all, 0 failed; build 0 warnings).
    Break proofs, each caught: no voice sent, a voice without an id, no speed / provider / version / voice-id check,
    and the shipped voice changed. Real run: the local API answered the recorded `assistant-request` for Hyderabadi
    House's number with `voice` `{"provider":"vapi","voiceId":"Naina","version":"2","speed":1.1}` and the eight
    restaurant tools.

## 2. Pilot

- [x] 2.1 **AWS (owner-approved):** redeploy the pilot; a real call to Hyderabadi House. Verify, recorded here: the
  call uses Naina, the order still completes, and the voice's latency as Vapi reports it.
  - *2026-11-17, done:* `cdk diff` showed only the function's code package; `cdk deploy` took 17 s (stack update),
    health 200, webhook without the secret 401. A real call to Hyderabadi House: the owner heard Naina; order placed
    in 190 ms; 14 turns, average turn 1,646 ms (slowest 2,182), voice 269 ms per reply as Vapi reports it
    (transcriber 570, endpointing 102, model 893). The kitchen email was skipped (`no_address`): the business's
    alert emails had been emptied by a settings save the evening before, not by this change.
