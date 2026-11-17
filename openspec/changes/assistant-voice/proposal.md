# Proposal: assistant-voice

## Why

The app sends Vapi no voice, so every call uses Vapi's default American voice. On the hosted pilot (2026-11-16) the
owner found that Indian dish and restaurant names ("Hyderabadi", "biryani", "haleem") sound wrong in it, and chose
Vapi's **Naina** (Indian American, female; Vapi voices version 2, about 430 ms, $0.02 a minute) in the Vapi dashboard.
The voice has to come from the app, because the app builds the assistant on every call: an assistant published in
Vapi and attached to the number would skip the menu, the tools and the orders.

## What Changes

- A platform voice setting, `Vapi:Assistant:Voice` (provider, voice id, version, speed), sent as the assistant's
  `voice` on every call. Unset sends no voice: Vapi's default, as today.
- `appsettings.json` sets the platform default: Vapi's `Naina`, version `2`, speed `1.1` (as the owner heard it).
- Startup checks: provider `vapi` only (other providers need other fields); a voice id; version `1`, `2` or
  `latest`; speed 0.25–2 (Vapi API reference, checked 2026-11-17). An invalid voice stops startup, as other voice
  settings do.

## Not in this change

- A voice per business (Admin → Settings). The platform default is applied in one place, where the assistant is
  built, so a business's own voice can take precedence there later.
- Other voice providers (Azure, ElevenLabs, Cartesia), pronunciation dictionaries, the transcriber.

## Impact

- `VapiAssistantOptions`, `VapiVoiceSettings.Validate`, `VapiAssistantBuilder.Build`, `appsettings.json`; unit tests.
- A redeploy of the pilot (owner-approved). Cost: Vapi's voice price per minute ($0.02 for Naina).
