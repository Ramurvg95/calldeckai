# Design: Business settings in the dashboard

## Context

See proposal.md (Why). Today:
- `BusinessProfile` (Domain) is one record. Its fields are positional (name, time zone, hours, service area, postal
  codes, greeting, approved guidance, additional instructions, enabled trades), plus init properties for
  notification emails, the transfer number and the transfer hours.
- `DynamoBusinessProfileStore` stores the whole profile as one JSON `Data` attribute at `T#{tenant}` / `PROFILE`,
  with a plain PutItem. There is no version and no condition.
- `BusinessProfileService.SaveAsync` validates with `BusinessProfileValidator` and throws
  `ValidationFailedException` holding `ValidationError(Field, Message)` items. Field names are camelCase
  (`notificationEmails`, `hours[2]`, `transferNumber`, …). Only `seed` calls it today.
- The dashboard API (`DashboardApi`) runs behind JWT and `TenantMembershipFilter`. The tenant comes from the
  membership, never from the request. Members have no roles.
- The assistant prompt is built per call from the profile (`AssistantPromptBuilder`). The greeting gets
  `DisclosureFormat` in front when it does not say it is an AI.

## Goals / Non-Goals

**Goals:**
- the owner can change every profile field from the dashboard;
- the same validation as seeding;
- no silent lost update;
- no new dependency and no AWS change.

**Non-Goals:** roles, per-category trade configuration, email verification, phone number management, a change
history.

## Decisions

### S1. Version and last change stored with the profile

The profile item gains three attributes next to `Data`:
- `Version` (number, starting at 1);
- `UpdatedAtUtc`;
- `UpdatedBy`, the member's user id (`sub`), shown on the page as "you" or as "another member". Members have no
  stored names.

New store method:

```csharp
Task<SavedProfile> ReplaceAsync(BusinessProfile profile, long expectedVersion, string updatedBy, CancellationToken ct);
Task<SavedProfile?> GetSavedAsync(CancellationToken ct);   // profile + Version + UpdatedAtUtc + UpdatedBy
```

- `ReplaceAsync` writes with `ConditionExpression: Version = :expected`. A profile seeded before this change has no
  `Version`; it is read as version 0, and the condition becomes `attribute_not_exists(Version) OR Version = :zero`.
- A failed condition throws `ProfileVersionConflictException`.
- `SaveAsync` (seed) is unchanged except that it now sets `Version` to the old version + 1 (read, then write).
  Seeding stays a developer's overwrite, and the docs say so.

*Alternative:* a hash of the JSON as the version (an ETag). Rejected: a number is easier to read in logs, and the
item is ours.

### S2. Settings API

`GET /api/settings` →

```json
{
  "version": 4,
  "updatedAtUtc": "2026-11-10T15:02:11Z",
  "updatedBy": "self" | "other" | null,
  "greetingAsSpoken": "Hi, you've reached the AI assistant for Rapid Plumbing. How can I help?",
  "limits": { "businessName": 100, "greeting": 300, "serviceAreaDescription": 500, "approvedGuidance": 2000, "additionalInstructions": 1000, "servicedPostalCodes": 500, "notificationEmails": 5 },
  "availableTrades": ["electrical", "hvac", "plumbing"],
  "settings": { "businessName": "…", "timeZone": "America/Chicago", "hours": [{ "day": "Monday", "opens": "08:00", "closes": "17:00" }], "serviceAreaDescription": "…", "servicedPostalCodes": ["62701"], "greeting": "…", "approvedGuidance": "…", "additionalInstructions": "…", "enabledTrades": ["plumbing"], "notificationEmails": ["…"], "transferNumber": "+1…", "transferHours": null }
}
```

`PUT /api/settings` with body `{ "version": 4, "settings": { … } }`:
- **200:** the same shape as GET, at the new version.
- **400:** problem details whose `errors` map each field to its messages (`{ "notificationEmails": ["'x' is not a
  valid email address."] }`). The keys are the validator's field names, so `hours[2]` is grouped by the page under
  hours.
- **409:** problem details plus the current settings (the GET shape) under `current`.
- **404:** no profile exists yet (the tenant was never seeded). The page says to contact support.

`greetingAsSpoken` comes from a new `AssistantPromptBuilder.SpokenGreeting(profile, limits)`. `Build` now uses it,
so the preview and the call can never differ.

`updatedBy` is reduced to `self`/`other` on the server, so other members' user ids are never sent to the browser.

The log on success is one line:
`Settings saved for tenant {Tenant} by {UserSub}: version {Version}, changed {Fields}`.
Fields is the list of changed top-level field names, compared with the stored profile, and never the values.

### S3. Where the settings logic lives

A new `BusinessSettingsService` (Application) does the following:
1. read the saved profile;
2. compare the version, and return a conflict without writing when it already differs;
3. validate (the existing validator);
4. call `ReplaceAsync`. A race between the read and the write is still caught by the condition;
5. return the changed field names.

The API only maps the results to HTTP. `BusinessProfileService.SaveAsync` (seed) stays as it is.

### S4. Settings page

- **Route and sidebar:** `/settings`, at the bottom of the sidebar with a gear icon (one new path in `Icon`).
- **Header:** the page h1 "Settings", "Last saved … by you / another member", and the note "Changes apply from the next
  call."
- **Section cards (h2):**
  1. **Business:** name, greeting (textarea with a counter) and, below it, "Callers hear:" with the preview. The
     preview is computed in the browser with the same disclosure rule while typing. The page labels it "preview";
     the saved text is the server's. Then the time zone, a `<select>` of `Intl.supportedValuesOf('timeZone')` with
     the US zones first.
  2. **Opening hours:** seven rows, Monday to Sunday. Each row has an "Open" switch and one or more `opens`–`closes`
     time inputs, with "Add hours" for a second interval and "Copy Monday to weekdays".
  3. **Service area:** a description textarea, and postal codes as a textarea (one per line, or separated by commas),
     with a count.
  4. **Services:** a checkbox for each available trade.
  5. **What the assistant may say:** approved tips and extra instructions, each a textarea with a counter, and the
     note that safety instructions come from the platform and cannot be changed.
  6. **Alerts:** up to five address inputs, with add and remove.
  7. **Transfers:** the transfer number (with a "+1…" hint), and a choice between "During opening hours" and "Custom
     hours" (the same hours editor).
- **Save bar:** a sticky bar at the bottom appears only when something has changed: "You have unsaved changes",
  with "Discard" and "Save changes". While saving, the button shows "Saving…" and is disabled. Success shows a
  polite status "Saved".
- **Errors:** 400 errors appear under their fields (`aria-describedby`, `aria-invalid`), with a summary at the top
  linking to each. The first error field gets focus.
- **409:** an alert: "Someone else saved these settings at {time}. Your changes were not saved." It offers "Load
  their version", which discards local edits, and "Keep editing".
- **Leaving with unsaved changes:** React Router's `useBlocker` shows an in-page confirmation ("Leave without
  saving?"), and `beforeunload` covers closing the tab.
- **State:** one `useReducer` holding the saved and the draft settings. "Changed" means the two differ by deep
  comparison.

*Alternative:* save each section on its own. Rejected: the API would need partial updates, and validation crosses
sections (the transfer hours use the time zone). One save is simpler and is what the spec asks.

### S5. Hours editing

- Times use `<input type="time">` (24 h values, shown in the browser's locale).
- The page checks only what it can show at once (closes after opens, no overlap). The server stays the authority,
  and its `hours[i]` errors are mapped back to the day row of interval *i*.
- Overnight intervals stay unsupported, as in the profile spec. The row says "Closes must be after opens".

## Risks / Trade-offs

- **[Re-seeding overwrites dashboard edits]** → Seeding is a developer command. It is documented, and the seed
  output now names the version it wrote.
- **[Any member can change alert addresses or the transfer number]** → This is accepted for the one-owner pilot. It
  is logged with who, and roles are a later change (out of scope).
- **[A typo in the transfer number sends callers to a stranger]** → The number must be valid E.164 (the existing
  validation), and the page shows it formatted beside the input. Verifying ownership (calling the number) is out of
  scope; noted for the pilot.
- **[Settings change mid-call]** → The assistant for a call in progress is not rebuilt. Bookings, transfers and
  alerts read the profile when they run, so a change can apply part-way through a call. Accepted, and the page says
  "from the next call".

## Migration Plan

Additive. Existing profile items have no `Version` and read as version 0; the first save writes 1. Nothing to run.
Rollback: the old code ignores the new attributes.
