# Design: Business types

## Context

See proposal.md. The call path today:
1. `VapiAssistantRequestHandler` resolves the tenant;
2. `AssistantService.BuildAsync` loads the profile and the enabled trades' definitions;
3. `AssistantPromptBuilder.Build` (the `assistant.v1.md` template) builds the prompt;
4. `VapiAssistantBuilder.Build` adds the fixed `FunctionTools` (`intake_update`, `check_availability`,
   `book_appointment`, `capture_lead`, `transfer_to_person`).

Tool calls go to `VapiToolDispatcher`, which runs any registered `IVapiTool` by name. `BusinessProfileValidator`
requires at least one trade. The profile is one JSON document (`DynamoBusinessProfileStore`).

## Goals / Non-Goals

**Goals:**
- one seam where a business type plugs in: the assistant, the tools and the settings sections;
- home services moved behind it with no behaviour change, proven by the existing tests passing unchanged;
- restaurants creatable now, so menus can be set up next.

**Non-Goals:** restaurant ordering, menus, and the kitchen screen (later changes); per-type safety rules (each pack
names its rules from `phone-ordering` on; home services keeps today's file).

## Decisions

### B1. The type on the profile

- **On the profile:** `BusinessProfile.BusinessType`, an enum `HomeServices | Restaurant`, as an init property
  defaulting to `HomeServices`. A stored profile without it therefore reads as home services, and no migration is
  run.
- **In the JSON:** it is `businessType: "home_services" | "restaurant"`.
- **Fixed after creation:**
  - `BusinessSettingsService` refuses a save whose type differs from the stored one (400 on `businessType`).
  - The admin create sets it.
  - The seed file may name it, with home services as the default.

*Alternative:* the type on the registry item only. Rejected: the call path reads the profile, not the registry, and
the profile is per tenant and cached per call.

### B2. Validation by type

`BusinessProfileValidator.Validate(profile, knownTrades, limits)`:
- **Home services:** as today, at least one known trade.
- **Restaurant:** `EnabledTrades` must be empty: "Restaurants have no trades."
- **Every other rule** (hours, time zone, greeting, alerts, transfer number) applies to both.

### B3. Type packs

```csharp
public interface IBusinessTypePack
{
    BusinessType Type { get; }
    IReadOnlySet<string> Tools { get; }                                    // tool names this type may use
    Task<AssistantPrompt?> BuildPromptAsync(BusinessProfile profile, CancellationToken ct);   // null: not ready
}
```

- **Where they live:** packs are in Application, registered in DI, and found by type through `BusinessTypePacks`
  (fails fast at startup if a type has no pack).
- **Home services:** `HomeServicesPack` contains today's `AssistantService` logic and the five tool names, unchanged.
- **Restaurants:** `RestaurantPack` has no tools and answers `BuildPromptAsync` with null until `phone-ordering`
  replaces it, so the caller hears today's "not set up yet" message.
- **The assistant service:** `AssistantService` becomes a thin router: load the profile, pick the pack, build.
- **Tools sent to Vapi:** `VapiAssistantBuilder.Build` gets the pack's tool names and sends only their definitions.
  The definitions stay in one place, keyed by name, so a shared tool such as `transfer_to_person` is defined once.

### B4. Tools checked per call

`VapiToolDispatcher` checks each tool call's name against the current tenant's pack before running it:
- **Outside the pack:** the result is `ToolError("That action is not available for this business.")` and nothing
  runs. It is logged as "Tool {Name} refused: not offered for business type {Type}".
- **Unknown names** are handled as today.

*Found during implementation (task 2.2):* the dispatcher's own tests run test-only tools ("slow_tool" and others) for
a home-services business. So the rule is: **a tool that some type offers runs only for the types that offer it**, and a
tool no type offers (test tools only) runs as before. A test checks that every production tool registered in the app
is offered by at least one pack, so a new tool cannot escape the check by being forgotten.

This is defence in depth: the assistant never receives the definition, so a refusal means something is wrong.

- *Revised after the commit (found 2026-11-11):* the first version read the profile before every `tool-calls`
  message. With storage hanging, that read came **before the safety screen**, and the "sparks" escalation answered
  after 1036 ms against its 1000 ms limit.
  - **Now:** the assistant request records the business's type on the conversation, also when the call is declined.
    The dispatcher reads it from the conversation it already has, so the check costs no read and no wait.
  - **Old calls:** a call recorded before types (no type on the conversation) runs its tools as before.
  - **Real calls:** Vapi always sends the assistant request before any tool call, because that is how the call gets
    its assistant.

### B5. API and dashboard

- **API:**
  - `MeResponse` gains `businessType`;
  - `SessionBusiness` gains `businessType`, read from the registry, which now stores it;
  - `AdminBusiness` and `CreateBusinessRequest` gain `type`, where trades are required only for home services;
  - `SettingsView.settings` gains `businessType`, read-only.
- **Dashboard:**
  - The admin create form has a type choice. Trades are shown only for home services.
  - Settings hides Services for restaurants.
  - Navigation stays the same in this change; Menu arrives with `restaurant-menu`.
- **Default greeting:** "Thanks for calling {name}. How can I help?" works for both types. The restaurant's ordering
  script comes in `phone-ordering`.

## Risks / Trade-offs

- **[A refactor of the call path breaks calls]** → No behaviour change is allowed, and the proof is that the whole
  existing suite (1300+ tests) passes without edits, other than adding the type to expected API responses. One real
  call to the demo business after the change (owner).
- **[A restaurant gets a call before ordering exists]** → It hears the same "not set up yet" as an unconfigured
  business, and the admin list shows "Ordering not available yet".

## Migration Plan

Additive. A profile without `businessType` is home services, and the registry items of existing businesses read as
home services. Nothing to run.
