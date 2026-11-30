# Confirmation texts to the caller

When a caller books an appointment or asks for a callback, the assistant asks whether they would like a text
confirmation. If they say yes, the backend texts their callback number. The backend writes the text from stored
facts; the AI model never writes it, so a text can never promise something the business did not agree to. Design:
`openspec/changes/caller-confirmations/design.md`.

All commands are bash, in WSL, from the repository root (`~/src/dispatch-ai`).

## 1. What is sent

| Text | When | Example |
|---|---|---|
| Booking confirmation | `book_appointment` confirmed a booking and the caller agreed | `Main Street Home Services via Calldeck AI: your appointment is confirmed for Tuesday, November 10 at 2 PM at 1 Main Street, Springfield 62701. Questions? Call +1 401 684 6065. Reply STOP to opt out.` |
| Callback confirmation | `capture_lead` stored a callback request and the caller agreed | `Main Street Home Services via Calldeck AI: we received your request and will call you back. Questions? Call +1 401 684 6065. Reply STOP to opt out.` |

- The business number is the number the caller dialled.
- Texts contain no prices, no arrival promises and no details of the problem, and a callback text never gives a time.
- They are plain GSM-7 at most two SMS segments: typographic characters are replaced, anything else outside GSM-7 is
  dropped, and a very long address is shortened.

**Consent:** the assistant asks first, and the tool argument `textConfirmation` must be exactly `true`. Missing,
`false` or anything else means no text, and the booking or request is not affected.

Each text is sent **at most once** per call. A failed text is retried at the call's next tool call and at the
end-of-call report. The call page in the dashboard has a "Texts to the caller" section showing each text as sent (with
the time) or not sent, with the reason:

- the caller did not ask for one;
- the caller has opted out of texts;
- there is no number that can receive texts;
- text sending is not set up;
- delivery failed.

**Opt-out:** numbers that opted out are kept platform-wide (one sender number serves every business in the pilot) and
are never texted again. A number is added when the text service reports it as opted out: Twilio error 21610, "Attempt
to send to unsubscribed recipient". Receiving STOP replies directly is a later step, and needs Twilio's
inbound-message webhook.

Logs carry the kind and outcome only, never the text or the number.

## 2. Settings

| Setting | Meaning | Default |
|---|---|---|
| `Messaging:Sender` | `folder` (local files), `twilio`, `fake` (tests only); unset: no text is sent, and each is recorded as "text sending is not set up" | unset; `folder` with `dotnet run` (launch profile) |
| `Messaging:OutboxDirectory` | Where `folder` writes | `outbox` (with `dotnet run`: `src/DispatchAi.Api/outbox/`, git-ignored) |
| `Messaging:Twilio:AccountSid` | The Twilio account | |
| `Messaging:Twilio:ApiKeySid`, `Messaging:Twilio:ApiKeySecret` | An API key and its secret (or, for local tests, the Account SID and auth token). **User Secrets only**, never in a file in the repository | |
| `Messaging:Twilio:From` or `Messaging:Twilio:MessagingServiceSid` | The sending number (E.164) or messaging service | |
| `Messaging:Twilio:TimeoutMilliseconds` | Each send's timeout | `1500` |

The automated tests never use `folder` or `twilio`. The suite passes with no text service configured, and the tests
that check texts use the in-memory fake.

## 3. Try it locally (Stage 1)

1. DynamoDB Local, the table and the demo business: [local-development.md](local-development.md), section 4.
2. Start the API: `dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099`.
3. Make a call that books or takes a callback, say yes to the text, or send one `capture_lead` tool call with
   `{ "name": "Pat Tester", "textConfirmation": true }` to the webhook, as for the alert emails
   ([notifications.md](notifications.md), section 3).
4. The API logs `Notification CallbackConfirmation on call <id> for tenant demo-main-street: Sent (1 number).` and
   writes a `.sms.txt` file to `src/DispatchAi.Api/outbox/`. **Delete the folder when you are done**: it holds caller
   details.

Verified 2026-11-09: one `capture_lead` with consent wrote one text to the caller ID `+15555550123`, with the demo
number `+1 401 684 6065`.

## Telnyx instead of Twilio (telnyx-texts)

Set `Messaging:Sender` to `telnyx`. Same texts, consent, opt-outs and claims; only the sending part differs.

| Setting | What | Default |
|---|---|---|
| `Messaging:Telnyx:ApiKey` | A Telnyx API v2 key. **User Secrets or Parameter Store only** | |
| `Messaging:Telnyx:From` | The toll-free (or 10DLC) number, E.164, assigned to a messaging profile with **API v2** | |
| `Messaging:Telnyx:MessagingProfileId` | Optional: sent with each message | |
| `Messaging:Telnyx:TimeoutMilliseconds` | Each send's timeout | `1500` |

- **Sending:** `POST https://api.telnyx.com/v2/messages` with `from`, `to` and `text` and a Bearer key; success is 200.
- **Opt-outs:** error `40300` "Blocked due to STOP message", returned at once by the send, adds the number to the
  opt-out list. Telnyx's docs also list 40300 in a legacy table as "number not assigned to messaging profile", so it
  counts only when the title says STOP or the detail says "block rule"; otherwise it is a plain refusal.
- **Before approval:** a toll-free number with verification pending is refused (`40329`); texts are recorded as not
  sent, as before A2P with Twilio.
- **Switching in AWS:** store the three parameters (the key as SecureString, without showing it:
  `read -rs -p "Telnyx API key: " K && aws ssm put-parameter ... --type SecureString --value "$K"`), set
  `/dispatch-ai/pilot/Messaging/Sender` to `telnyx`, and redeploy or wait for the next cold start. Back to Twilio:
  set it to `twilio`.

### What the carrier registration must say (texting-compliance)

The texts and the website are written to match the 10DLC registration of the brand **Calldeck AI** (Celestial AI
LLC, https://calldeckai.com). Keep the campaign form in step with them:

- **Sender:** every text starts "<business> via Calldeck AI:" (`ConfirmationTexts.PlatformBrand`); change the brand
  only together with the registration.
- **Opt-in (verbal):** the assistant asks, in fixed words, "Would you like a text confirmation? Message and data rates
  may apply, and you can reply STOP anytime." The SMS Terms page (https://calldeckai.com/sms-terms) quotes it.
- **Embedded phone number: yes** (texts may say "Questions? Call +1 ..."). **Embedded links: no.**
- **Samples:** use the website's, with "[Restaurant name]" for the business: order confirmed, pickup time changed
  (pickup-change) and order ready.

## 4. Owner: Twilio and A2P 10DLC (task 4.3)

Needed before any real text. Nothing here is set up yet.

1. A Twilio number that can send SMS: a US local number, $1.15 a month.
2. **A2P 10DLC registration** of the brand and the campaign. US carriers filter unregistered business texts from local
   numbers. Approval takes days to weeks (**unverified**), and the onboarding fees are on Twilio's 10DLC page
   (**unverified**).
3. An API key (Twilio console), stored with:

   ```bash
   dotnet user-secrets set "Messaging:Twilio:AccountSid" "<AC...>" --project src/DispatchAi.Api
   dotnet user-secrets set "Messaging:Twilio:ApiKeySid" "<SK...>" --project src/DispatchAi.Api
   read -rs SECRET && dotnet user-secrets set "Messaging:Twilio:ApiKeySecret" "$SECRET" --project src/DispatchAi.Api >/dev/null; unset SECRET
   dotnet user-secrets set "Messaging:Twilio:From" "<+1...>" --project src/DispatchAi.Api
   ```

4. Start the API with `-- --Messaging:Sender=twilio`. Make one real call that books and agrees to a text, and record the
   result in [manual-e2e-test.md](manual-e2e-test.md).
5. **Legal check for the owner:** whether a verbal "yes" on a recorded-free call is enough consent for a transactional
   confirmation text. This is not decided here.

**Checked 2026-11-09 against Twilio's docs:**
- the endpoint: `POST /2010-04-01/Accounts/{AccountSid}/Messages.json`, form-encoded `To`, `From` or
  `MessagingServiceSid`, and `Body`, with HTTP Basic auth;
- error 21610.

**From memory:** reading the error's `code` field from the JSON body, and the meaning of 21211 and 21614 (invalid
and non-mobile number). The adapter does not depend on them: every other 4xx is a final "rejected", 429 is
"throttled", and 5xx and timeouts are "unavailable".

Cost: [cost-assumptions.md](cost-assumptions.md).
