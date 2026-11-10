# Google Calendar

When a business connects its Google Calendar, the assistant offers callers only times that are free in that calendar
(and inside business hours, and not already booked), and every booking is added to it as an event. If the calendar
cannot be reached, or Google no longer accepts the saved access, callers are offered a callback instead: the
assistant never books blind. Design: `openspec/changes/google-calendar-booking/design.md`.

All commands are bash, in WSL, from the repository root (`~/src/dispatch-ai`).

## 1. Try it locally without Google (the fake calendar)

The fake calendar keeps events in memory (lost when the API stops) and has a fake consent step, so the whole flow can
be tried before any Google account exists.

1. DynamoDB Local, the table and the demo business: [local-development.md](local-development.md), section 4.
2. Start the API with the fake calendar:

   ```bash
   dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099 -- --Calendar:Provider=fake
   ```

3. Start the dashboard and sign in ([manual-e2e-test.md](manual-e2e-test.md), setup step 5).
4. Open **Calendar** in the header, click **Connect Google Calendar**. With the fake there is no consent page: you
   come straight back to "Your calendar is connected" with "Fake business calendar".
5. Bookings made through the assistant now also appear in the fake calendar (visible to tests; there is no viewer).

**Disconnect the fake calendar when you are done** (Calendar page, **Disconnect**). The connection is stored in the
database, but the fake calendar exists only while the API runs with `--Calendar:Provider=fake`. If the API is started
without it, every caller is offered a callback instead of times, and the API logs
`Calendar provider 'fake' is not configured; start the API with Calendar:Provider=fake.` (found on the 2026-11-09
test calls). Starting the API with the setting again makes bookings work; no reconnection is needed.

## 2. Owner: create the Google Cloud project and OAuth client (task 6.2)

One-time, free. The screens below are described from memory (Google changes the console often); the names of the
settings are what matter.

1. Go to <https://console.cloud.google.com>, sign in with the Google account that owns the business calendar, and
   create a project, for example "Dispatch AI dev".
2. **APIs & Services → Library:** enable **Google Calendar API**.
3. **OAuth consent screen** (or "Google Auth Platform → Branding / Audience"):
   - User type **External**; app name "Dispatch AI (dev)"; your email as support and developer contact.
   - Leave the publishing status at **Testing** and add your own Google account under **Test users**.
   - Scopes (Data access): add exactly these three:
     - `https://www.googleapis.com/auth/calendar.freebusy`
     - `https://www.googleapis.com/auth/calendar.events.owned`
     - `https://www.googleapis.com/auth/calendar.calendarlist.readonly`
4. **Credentials → Create credentials → OAuth client ID:** type **Web application**, authorised redirect URI
   `http://localhost:5173/api/calendar/callback` (the dashboard's dev server forwards it to the API).
5. Copy the client ID and secret into User Secrets (never into a file in the repository, never into a chat):

   ```bash
   dotnet user-secrets set "Calendar:Google:ClientId" "<client id>" --project src/DispatchAi.Api
   dotnet user-secrets set "Calendar:Google:ClientSecret" "<client secret>" --project src/DispatchAi.Api
   ```

6. Start the API with Google instead of the fake:

   ```bash
   dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099 -- --Calendar:Provider=google
   ```

   Then in the dashboard: **Calendar → Connect Google Calendar**, approve the three permissions, and choose which
   calendar bookings go into.

## 3. Limits to know

- **Testing mode:** Google issues refresh tokens that **expire after 7 days** to an app in "Testing" status (Google
  OAuth documentation, checked 2026-11-08). After that the dashboard shows **Reconnect needed** and callers are offered
  callbacks until you reconnect. Publishing and verifying the app removes this; decide before any pilot.
- **100 refresh tokens per Google account per OAuth client:** connecting the same account more often than that
  silently invalidates the oldest (same source). One business per account is far below it.
- **Calendar API quotas:** standard use is free; 600 requests per minute per user (Calendar API quota page, checked
  2026-11-08). A call uses one request per availability check and two per booking.
- **What the event contains:** the problem, the caller's name, callback number and the service address: this is the
  business's own calendar. Nobody is invited and Google sends no emails. These details are never written to our logs.
- **Editing in Google:** an event you move or delete only changes future availability; it does not change or cancel
  our appointment record.

## 4. Troubleshooting

| What you see | Likely cause | What to do |
|---|---|---|
| "Calendar connection is not configured on this server" | The API was started without `--Calendar:Provider` | Start it with `--Calendar:Provider=fake` or `google` |
| Google says `redirect_uri_mismatch` | The redirect URI in the OAuth client differs from `http://localhost:5173/api/calendar/callback` | Copy it exactly into the client's authorised redirect URIs |
| Google says the app is not verified / access blocked | Your account is not a test user | Add it under **Test users** on the consent screen |
| "The connection took too long or was already used" | The consent page was left open for more than 10 minutes, or reloaded | Click **Connect** again |
| **Reconnect needed** after a week | Testing-mode refresh token expired | Click **Reconnect Google Calendar** |
| Callers are offered callbacks instead of times | The calendar is unreachable or needs reconnecting | Check the Calendar page; the API log shows `Tool check_availability … error` lines |
