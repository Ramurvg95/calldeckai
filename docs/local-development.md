# Local development

Stage 1 of the hosting plan: everything runs on your machine. No AWS account, AWS credentials or AWS resources
are needed to build, run or test the system.

Commands are shown for **PowerShell** on Windows unless noted. Commands were last verified on 2026-10-28.

## 1. Prerequisites

| Tool | Version | Needed for | Check |
|---|---|---|---|
| .NET SDK | 10.0.203 or a later 10.0 SDK (pinned by `global.json`) | Everything | `dotnet --version` |
| Java runtime | 17 or newer (21 LTS recommended) | DynamoDB Local, option A (from milestone M1) | `java -version` |
| Node.js | 24.x | Dashboard (`web/`, from milestone M8) | `node --version` |
| Git | any recent | Source control | `git --version` |

Docker Desktop is **optional**. It is only an alternative way to run DynamoDB Local (option B).

**Windows Smart App Control must be off on a development machine.** Smart App Control blocks executables and
DLLs that Microsoft's reputation service doesn't recognise, and every fresh build produces new, unknown files.
With it on, `dotnet run` and `dotnet test` fail intermittently with "An Application Control policy has blocked
this file". Turn it off in **Settings → Privacy & security → Windows Security → App & browser control → Smart App
Control**. Microsoft Defender antivirus keeps running. **Warning:** on the machine this was verified on
(Windows 11 25H2, October 2026 updates), Windows states that once Smart App Control is turned off it cannot be
turned back on without resetting the PC. Some 2026 articles say otherwise, so trust the dialog on your own
machine. To check its state:

```powershell
(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy').VerifiedAndReputablePolicyState  # 0 = Off, 1 = On, 2 = Evaluation
```

Install Java 21 (Microsoft Build of OpenJDK) with winget. This needs administrator approval; open a new
terminal afterwards so `java` is on `PATH`:

```powershell
winget install --id Microsoft.OpenJDK.21 --source winget
```

## 2. Build and test

From the repository root:

```powershell
dotnet build DispatchAi.slnx
dotnet test --solution DispatchAi.slnx
```

- Warnings are errors (`Directory.Build.props`). A build with any warning fails.
- `dotnet test` runs in **Microsoft.Testing.Platform** mode (`global.json`). That mode needs `--solution`
  (or `--project`) in front of the path: `dotnet test DispatchAi.slnx` without the flag is rejected.
- To run one project: `dotnet test --project tests/DispatchAi.LambdaTests`.
- To see each test and any output it writes (for example the Lambda start-up timing), add `--output detailed`.
- Exit code `8` means "zero tests ran". Every test project now has tests, so treat it as a failure (for example,
  a filter that matched nothing).

### Building from WSL

If you work in a WSL terminal with the repository on the Windows drive (`/mnt/c/...`), either run the Windows SDK
from WSL (`dotnet.exe build DispatchAi.slnx`, `dotnet.exe test --solution DispatchAi.slnx`) or fix the drive's
mount options first. When `/mnt/c` is mounted with `uid=0` (check with `mount | grep ' /mnt/c '`), every file
looks root-owned, Linux `dotnet` cannot set file timestamps, and the build fails with
`MSB3374: The last access/last write time on file "...Up2Date" cannot be set`. The fix needs `sudo` and a WSL restart:

```bash
# /etc/wsl.conf
[automount]
options = "metadata,uid=1000,gid=1000"
```

Then run `wsl --shutdown` from PowerShell and open a new WSL terminal.

**Fallback when Windows blocks test DLLs** (Smart App Control on, see section 1) and the mount is not fixed: build and
test a copy of the repository inside the WSL file system with Linux `dotnet`. Edit files in the original as usual and
re-sync before each run:

```bash
rsync -a --delete --exclude bin --exclude obj --exclude .git --exclude TestResults --exclude node_modules \
  /mnt/c/GIT/dispatch-ai/ ~/build/dispatch-ai/
cd ~/build/dispatch-ai && dotnet test --solution DispatchAi.slnx
```

## 3. Run the API locally

```powershell
dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099
```

In a second terminal:

```powershell
curl.exe -i http://127.0.0.1:5099/health   # expect: HTTP/1.1 200 OK ... Healthy
```

Stop the API with `Ctrl+C`.

The same build also runs in AWS Lambda. The Lambda adapter only activates when the `AWS_LAMBDA_FUNCTION_NAME`
environment variable is set, which AWS does inside Lambda. Never set that variable locally, except in
`tests/DispatchAi.LambdaTests`, where it is set on purpose.

### The dashboard (`web/`)

React + TypeScript + Vite + Tailwind. Dependency versions are pinned exactly in `web/package.json`, with
`package-lock.json` committed; install with `npm ci` so you get exactly those.

```bash
cd web
npm ci              # once, and after package-lock.json changes
npm run dev         # http://localhost:5173, forwarding /api to the API on http://127.0.0.1:5099
npm run build       # type-check (tsc -b), production build into web/dist, then the secret scan
npm run lint        # ESLint; any warning fails
npm test            # Vitest + Testing Library, in jsdom
```

`npm run build` fails if the bundle contains a secret (`scripts/scan-bundle.ts`): any value from the API project's User
Secrets (for example the Vapi webhook secret and the `user-jwts` signing key), any newline-separated value in the
`SECRET_SCAN_VALUES` environment variable (for CI), or a well-known key format (AWS, private keys, JWTs, Stripe,
GitHub, Slack, Google). It also fails if the bundle loads anything from a third-party server: web fonts, CDNs, or
scripts and stylesheets from another origin. It names the file and the kind of finding, never the value. Run it alone
with `npm run scan:secrets`.

**Pages.**

| Path | Page |
|---|---|
| `/` | Overview: the week's figures, calls per day, the calls that need follow-up, the latest calls |
| `/calls` | All calls, with search (name, phone digits, problem) and filters; filters stay in the address, so a filtered view can be bookmarked |
| `/conversations/{id}` | One call: summary, transcript, booking or callback, alerts, texts, transfer and timing (alert emails link here) |
| `/calendar` | The connected calendar |
| `/settings` | The business's settings: name, greeting (with what callers hear), time zone, opening hours, service area, services, what the assistant may say, alert addresses, transfers |
| `/menu` | Restaurants only: the live menu with today's sold-out switches (every member), and for owners the draft editor, CSV upload, publish and versions ([restaurant-menu.md](restaurant-menu.md)) |
| `/team` | Owners only in the sidebar: the business's members and invitations; invite, re-send, revoke, remove |
| `/join?code=…` | Accepting an invitation ([onboarding.md](onboarding.md)) |
| `/admin` | Platform admins only: every business, creating one, and each business's settings, phone number and team |

**Settings.** The page saves every section at once and shows each validation error next to its field.
- **Two people editing at once:** the settings carry a version. A save based on an older version is refused, and the
  page offers to load the newer settings.
- **Logging:** each save is logged with who saved it and the names of the fields changed, never their values.
- **Timing:** changes apply from the next call.
- **Re-seeding:** running `seed` again **replaces** settings edited in the dashboard (see "Seed the demo tenant").

**Look and feel.** The design tokens (brand, status and surface colours) are in `src/index.css`, and the shared pieces
(cards, status pills, buttons, empty states, icons, the calls-per-day chart) are in `src/components/`. Status colours
are checked for contrast by `src/components/tokens.test.ts`. There is no UI library, icon package or web font.

The build and test tools use native binaries (esbuild, Rollup). With Smart App Control on, Windows blocks them, so run
these in WSL; if the repository is on `/mnt/c`, use the WSL copy described in "Building from WSL" above.

## 4. Local database: DynamoDB Local

The application uses Amazon DynamoDB (design decision D7). Locally it uses **DynamoDB Local**, a free emulator
from AWS that runs on your machine and never contacts AWS. Choose **one** option. All of them listen on
`http://localhost:8000`.

The API (in the `Development` environment) and the integration tests expect it at `http://localhost:8000`.
Integration tests create and delete their own uniquely named tables; if the emulator is not running they fail within
a few seconds with instructions for starting it. To use a different endpoint for tests, set `DYNAMODB_LOCAL_URL`.

### Option A (recommended): Java runtime, no Docker

1. Install Java 17+ (section 1).
2. Download and verify DynamoDB Local v3 into a folder **outside** the repository:

   ```powershell
   $dir = "$env:USERPROFILE\tools\dynamodb-local"
   New-Item -ItemType Directory -Force $dir | Out-Null
   Invoke-WebRequest https://d1ni2b6xgvw0s0.cloudfront.net/v3.x/dynamodb_local_latest.zip -OutFile "$dir\dynamodb_local_latest.zip"
   Invoke-WebRequest https://d1ni2b6xgvw0s0.cloudfront.net/v3.x/dynamodb_local_latest.zip.sha256 -OutFile "$dir\dynamodb_local_latest.zip.sha256"
   $expected = (Get-Content "$dir\dynamodb_local_latest.zip.sha256").Split(' ')[0]
   $actual = (Get-FileHash "$dir\dynamodb_local_latest.zip" -Algorithm SHA256).Hash.ToLower()
   if ($expected -ne $actual) { throw "Checksum mismatch: do not use this download." }
   Expand-Archive "$dir\dynamodb_local_latest.zip" -DestinationPath $dir -Force
   ```

3. Start it. `-inMemory` keeps nothing on disk, which is what tests want:

   ```powershell
   Set-Location "$env:USERPROFILE\tools\dynamodb-local"
   java "-Djava.library.path=./DynamoDBLocal_lib" -jar DynamoDBLocal.jar -inMemory -port 8000 -disableTelemetry
   ```

   To keep data between restarts while developing, replace `-inMemory` with `-sharedDb -dbPath <folder>`. If the
   folder is inside the repository, use `.dynamodb/`, which is git-ignored.

4. Check that it is answering. Run this from a second terminal. The credentials are deliberately fake:
   DynamoDB Local doesn't check signatures.

   ```powershell
   Invoke-RestMethod -Method Post -Uri http://localhost:8000 -ContentType 'application/x-amz-json-1.0' -Body '{}' -Headers @{
     'X-Amz-Target'  = 'DynamoDB_20120810.ListTables'
     'X-Amz-Date'    = '20260101T000000Z'
     'Authorization' = 'AWS4-HMAC-SHA256 Credential=local/20260101/us-east-1/dynamodb/aws4_request, SignedHeaders=host;x-amz-date, Signature=dummy'
   }
   # expect: TableNames
   #         ----------
   #         {}
   ```

   Stop DynamoDB Local with `Ctrl+C` in its terminal.

#### Option A in WSL (bash)

If Java is installed in WSL instead of Windows, run DynamoDB Local there. WSL forwards `localhost` ports, so a
Windows-side `dotnet.exe test` or the PowerShell check above still reaches it at `http://localhost:8000`.

```bash
sudo apt install openjdk-21-jre-headless          # once; check with: java -version
dir=~/tools/dynamodb-local && mkdir -p "$dir" && cd "$dir"
curl -fLO https://d1ni2b6xgvw0s0.cloudfront.net/v3.x/dynamodb_local_latest.zip
curl -fLO https://d1ni2b6xgvw0s0.cloudfront.net/v3.x/dynamodb_local_latest.zip.sha256
sha256sum -c dynamodb_local_latest.zip.sha256     # expect: dynamodb_local_latest.zip: OK
unzip -o dynamodb_local_latest.zip
java -Djava.library.path=./DynamoDBLocal_lib -jar DynamoDBLocal.jar -inMemory -port 8000 -disableTelemetry
```

Check it from a second WSL terminal:

```bash
curl -s -X POST http://localhost:8000 -H 'Content-Type: application/x-amz-json-1.0' \
  -H 'X-Amz-Target: DynamoDB_20120810.ListTables' -H 'X-Amz-Date: 20260101T000000Z' \
  -H 'Authorization: AWS4-HMAC-SHA256 Credential=local/20260101/us-east-1/dynamodb/aws4_request, SignedHeaders=host;x-amz-date, Signature=dummy' \
  -d '{}'
# expect: {"TableNames":[]}
```

### Option B: Docker Desktop

```powershell
docker run --rm -p 8000:8000 amazon/dynamodb-local:latest -jar DynamoDBLocal.jar -inMemory -disableTelemetry
```

### Option C: LocalStack

LocalStack emulates many AWS services, including DynamoDB. It is heavier than this project needs and is not
recommended. Use it only if you already run it, and point the application at its DynamoDB endpoint instead of
port 8000.

### Credentials for DynamoDB Local

DynamoDB Local accepts **any** access key and region. They must not be real. When `DynamoDb:ServiceUrl` is set,
the application and the tests use the fixed access key `local` and region `us-east-1`, and never look for real
credentials. Never put real AWS keys in this repository, in `appsettings*.json` or in User Secrets for local work.

Without `-sharedDb`, DynamoDB Local keeps a **separate database per access key and region**. That is why the checks
above use `Credential=local/.../us-east-1/...`: with any other key you would not see the application's tables.

### Create the application table

The API uses one table (design D7). Create it, with its `GSI1` index and TTL, by running the idempotent `init-table`
command. Run it again at any time; it changes nothing if the table is already correct, and it stops with an error if
a table with that name has a different schema.

```powershell
dotnet run --project src/DispatchAi.Api -- init-table
# expect: Table 'dispatch-local' is ready at http://localhost:8000 (index GSI1, TTL on ExpiresAt).
```

The endpoint and table name come from `src/DispatchAi.Api/appsettings.Development.json` (`DynamoDb:ServiceUrl`,
`DynamoDb:TableName`). With `-inMemory`, the table disappears when DynamoDB Local stops, so run `init-table` again
after each restart.

### Seed the demo tenant

`seed/demo-tenant.json` describes a demo business (profile with plumbing, HVAC and electrical enabled, a plumbing
gate-code booking question, HVAC "unusual noise or odour" set to lead only, one phone number, one dashboard user). It contains no secrets. Load it, after `init-table`, with:

```powershell
dotnet run --project src/DispatchAi.Api -- seed                        # default: seed/demo-tenant.json
dotnet run --project src/DispatchAi.Api -- seed seed/other-tenant.json # another file
# expect: Seeded tenant 'demo-main-street' from ...: profile (version 1; replaces any settings edited in the dashboard), 2 trade configuration(s), 1 phone number(s), 1 member(s).
```

- Running it again writes the same items again: every item is an upsert keyed by the ids in the file. The profile's
  version goes up each time.
- **It replaces the business's settings with the file's**, including anything changed on the dashboard's Settings
  page. To keep dashboard edits, do not re-seed; to keep them across a DynamoDB Local restart, copy them into a
  `seed/*.local.json` file (git-ignored) and seed from that.
- It goes through the normal validation, so an invalid profile or a phone number already used by another tenant
  is reported and the command exits with code 1.
- It runs only in the `Development` environment.
- The phone number in the file is the project's Vapi test number (`+14016846065`) and its Vapi phone number id.
  Neither is a secret; the webhook secret lives only in User Secrets. If the number changes, edit `e164` and
  `providerNumberId` and run `seed` again.

### Known differences from real DynamoDB

These come from the AWS documentation:

- It never throws `TransactionConflictException`. Booking-conflict handling is covered by a test double, plus a
  cloud smoke test in Stage 2 (design decision D13).
- Point-in-time recovery is not supported.
- Table names are case-insensitive.

## 5. Secrets: .NET User Secrets

Secrets (for example the Vapi webhook secret, from milestone M5) are never committed. Locally they live in .NET
User Secrets. These are stored in your Windows profile under `%APPDATA%\Microsoft\UserSecrets\<UserSecretsId>`,
outside the repository, and are loaded automatically when the API runs in the `Development` environment.

```powershell
dotnet user-secrets list --project src/DispatchAi.Api
dotnet user-secrets set "Example:Key" "example-value" --project src/DispatchAi.Api
dotnet user-secrets remove "Example:Key" --project src/DispatchAi.Api
```

Secrets the application uses:

| Name | Used for |
|---|---|
| `Vapi:WebhookSecret` | The shared secret Vapi sends in the `X-Vapi-Secret` header. Without it, every webhook request is rejected with 401. |
| `Vapi:PreviousWebhookSecret` | Optional. The old secret, still accepted while you rotate to a new one; remove it afterwards. |

Generate a long random value for the webhook secret, for example:

```powershell
dotnet user-secrets set "Vapi:WebhookSecret" ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) --project src/DispatchAi.Api
``` User Secrets are not encrypted.
They protect against accidental commits, not against someone with access to your Windows account.

### Dashboard sign-in tokens (`dotnet user-jwts`)

The dashboard API (`/api/*`) needs a JWT bearer token. Locally, `dotnet user-jwts` issues them: it keeps the signing
key in User Secrets and the (non-secret) issuer and audiences in `appsettings.Development.json`. The token's `sub` is
the name you give, and it must be a member of a tenant: the demo seed makes `demo-owner` a member of the demo business.

```powershell
dotnet user-jwts create --name demo-owner --project src/DispatchAi.Api --output token   # prints the token
dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099                      # in another terminal
curl.exe -H "Authorization: Bearer <token>" http://127.0.0.1:5099/api/me
# expect: {"userId":"demo-owner","tenantId":"demo-main-street","businessName":"Main Street Home Services","timeZone":"America/Chicago","notificationsConfigured":true}
```

**More people, for trying onboarding ([onboarding.md](onboarding.md)).** Make a token for any name. Add an email to
see the "wrong account" check:

```powershell
dotnet user-jwts create --name platform-owner --project src/DispatchAi.Api --output token   # then: grant-admin platform-owner
dotnet user-jwts create --name new-owner --project src/DispatchAi.Api --output token
dotnet user-jwts create --name new-owner --claim email=owner@rapid.example --claim email_verified=true --project src/DispatchAi.Api --output token
dotnet run --project src/DispatchAi.Api -- grant-admin platform-owner    # revoke-admin to undo; Development only
```

- **Tokens without an email.** These can accept invitations only because `Invitations:AllowUnverifiedEmail` is true
  in `appsettings.Development.json`. The app refuses to start with it anywhere else.
- **Invitation emails** are written to `src/DispatchAi.Api/outbox/` (git-ignored), like alert emails.

No token gives 401; a token whose user is not a member of any business gives 403. A user in several businesses picks
one with the `X-Tenant-Id` header. A tenant id in the query string is always ignored.

## 6. Working without AWS

Nothing in Stage 1 calls AWS, and the automated tests must pass with no AWS configuration at all (spec
`platform-operations`). To check that your shell has no AWS configuration that could leak into a run:

```powershell
Get-ChildItem Env:AWS_* -ErrorAction SilentlyContinue   # expect: no output
Test-Path "$env:USERPROFILE\.aws\credentials"           # expect: False (or credentials you never use here)
```

## 7. Live calls through Vapi (from milestone M5)

**Hosted instead:** the AWS pilot gives Vapi a fixed address, with no tunnel and no laptop needed. See
[aws-pilot.md](aws-pilot.md). This section is for testing local changes with real calls.

Vapi must reach your local API over public HTTPS. A **Cloudflare quick tunnel** forwards a temporary
`https://<random-words>.trycloudflare.com` address to `http://127.0.0.1:5099`. It is free and needs no Cloudflare
account. **Only run it while you are actively testing**: anyone who learns the address can reach the API (the webhook
still requires the secret, and the dashboard API a token).

### One-time setup

1. **Vapi account and number.** The project uses one free Vapi number: **+1 (401) 684-6065**, phone number id
   `bafddeb0-34b2-4521-b1cc-e4f35b91a8ac`. Both are in `seed/demo-tenant.json`; neither is a secret. The Vapi private
   API key is **not** needed by this backend and must never be put in the repository or a chat.
2. **Webhook secret** in User Secrets (a random value; never printed):

   ```bash
   dotnet user-secrets set "Vapi:WebhookSecret" "$(python3 -c 'import secrets; print(secrets.token_urlsafe(32))')" --project src/DispatchAi.Api >/dev/null
   ```

3. **Install `cloudflared`** without `sudo`, checking the download against the checksum Cloudflare publishes in the
   release notes. Verified with release `2026.10.1`:

   ```bash
   V=2026.10.1
   curl -fsSL -o /tmp/cloudflared https://github.com/cloudflare/cloudflared/releases/download/$V/cloudflared-linux-amd64
   curl -s https://api.github.com/repos/cloudflare/cloudflared/releases/tags/$V | grep -o 'cloudflared-linux-amd64: [0-9a-f]\{64\}'
   sha256sum /tmp/cloudflared          # must equal the value printed above
   mkdir -p ~/.local/bin && install -m 0755 /tmp/cloudflared ~/.local/bin/cloudflared && rm /tmp/cloudflared
   cloudflared --version               # open a new terminal first if the command is not found
   ```

### Each test session

```bash
# 1. DynamoDB Local, table and demo business (section 4). Then, in one terminal, the tunnel first: it prints its
#    address, https://<random-words>.trycloudflare.com (and returns errors until the API is up).
cloudflared tunnel --no-autoupdate --url http://127.0.0.1:5099
# 2. In another terminal, the API, told its public address: the assistant's tools call <address>/webhooks/vapi.
dotnet run --project src/DispatchAi.Api --urls http://127.0.0.1:5099 -- --Vapi:PublicBaseUrl=https://<random-words>.trycloudflare.com
# 3. Check it from anywhere:
curl -s https://<random-words>.trycloudflare.com/health      # expect: Healthy
```

Without `Vapi:PublicBaseUrl` the API cannot build the assistant: callers hear "Sorry, our assistant is not available
right now" and the API logs an error naming the setting.

The address changes **every time** the tunnel starts, so update it in Vapi at the start of each session (below).
A fixed address needs a named tunnel, which needs a Cloudflare account and a domain; not worth it for the MVP.

### Pointing Vapi at the tunnel

The webhook secret reaches the API as the `X-Vapi-Secret` header through a Vapi **credential** attached to the
phone number (confirmed on real calls, 2026-10 and 2026-11-12):

1. **The credential, once:** in the Vapi dashboard, **Integrations → Server Configuration**, a **Bearer Token**
   credential (for example `dispatch-local-webhook`):
   - **Header Name:** `X-Vapi-Secret`;
   - **Include Bearer Prefix:** off;
   - **Token:** the webhook secret, and nothing else (44 characters: no `Vapi:WebhookSecret =`, no quotes, no
     spaces). Print it in your own terminal with
     `dotnet user-secrets list --project src/DispatchAi.Api | sed -n 's/^Vapi:WebhookSecret = //p'`.
   After the secret is rotated, update this token too.
2. **Each session:** **Phone Numbers → +1 (401) 684-6065**, in the **Server URL** panel:
   - **Server URL:** `https://<random-words>.trycloudflare.com/webhooks/vapi`;
   - **Authorization Credential:** the credential above;
   - **Assistant:** empty, so that Vapi asks the API for the assistant on every call.

The assistant's tools, whose URLs come from the per-call assistant, get no credential: the API puts the secret in each
tool's `server.headers` itself.

**If calls are rejected (401):** the API logs what arrived without showing it, for example "Presented value: 302
characters (configured: 44); starts with 'Bearer ': False…". A different length means the credential's token holds the
wrong text.

**If the tunnel never answers:** `cloudflared` may log `Register tunnel error … Tunnel not found` instead of
`Registered tunnel connection`. Stop it and start a new one; the address will change.

When you finish, stop the tunnel (Ctrl+C) and, ideally, clear the server URL in Vapi.

## 7b. Google Calendar

Connecting a business's Google Calendar, trying it with the built-in fake calendar, and the owner's one-time Google
Cloud setup: [google-calendar.md](google-calendar.md).

## 7c. Alert emails to the business

Safety escalations and urgent requests are emailed to the business. Locally they are written as `.eml` files to
`src/DispatchAi.Api/outbox/` (git-ignored: they contain caller details) instead of being sent:
[notifications.md](notifications.md).

## 7d. Transfer to a person

When a caller asks for a person, the backend decides whether to transfer the call to the business's transfer number,
and leaves a callback lead first: [live-transfer.md](live-transfer.md).

## 7e. Confirmation texts to the caller

With the caller's consent, bookings and callback requests are confirmed by text. Locally they are written as
`.sms.txt` files to `src/DispatchAi.Api/outbox/` instead of being sent: [caller-confirmations.md](caller-confirmations.md).

## 7f. Voice settings and call timing

How the assistant listens (speech recognition, key terms), what it says while a tool runs or the caller is silent,
and how each call's turn timing is measured: [manual-e2e-test.md](manual-e2e-test.md), "Voice settings and call
timing".

## 8. Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `An Application Control policy has blocked this file` (from `dotnet run` or `dotnet test`) | Windows Smart App Control is on | Turn it off (section 1) and run the command again |
| `dotnet test` exits with code 8 | A test project ran zero tests | Check the project or filter; every test project should run tests |
| `MSB3374: ... Up2Date cannot be set` (Linux `dotnet` in WSL) | `/mnt/c` is mounted with `uid=0` | Use `dotnet.exe`, or fix the mount options ("Building from WSL", section 2) |
| `Testing with VSTest target is no longer supported` | `global.json` is missing or not picked up | Run commands from the repository root |
| DynamoDB Local: `Address already in use` | Port 8000 is taken | Stop the other process, or use `-port 8001` and point the app at it |
| `java` is not recognised after installing | `PATH` has not been refreshed | Open a new terminal |
| `cloudflared: command not found` right after installing | `~/.local/bin` joins `PATH` at the next login | Open a new terminal, or run `~/.local/bin/cloudflared` |
| The tunnel address returns an error page | The API is not running on port 5099, or the tunnel was restarted with a new address | Start the API first; update the address in Vapi |
