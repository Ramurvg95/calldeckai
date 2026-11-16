# Design

## Context

See proposal.md for why. What exists today, from the code:

- **The API is already Lambda-ready:**
  - `AddAWSLambdaHosting(LambdaEventSource.HttpApi)` is in `DispatchAiApp`;
  - `tests/DispatchAi.LambdaTests` sends API Gateway v2 events to it (health, a 401 webhook, a 404, no OpenAPI
    outside Development).
- **Configuration** is plain ASP.NET Core:
  - `DynamoDb:*` (no `ServiceUrl` means real DynamoDB);
  - `Vapi:WebhookSecret`, `Vapi:PreviousWebhookSecret`, `Vapi:PublicBaseUrl`;
  - `Notifications:Sender` (`ses` exists, with `SesEmailSender`) and `Notifications:FromAddress`;
  - `Messaging:Sender` (`twilio` exists) and `Messaging:Twilio:{AccountSid, ApiKeySid, ApiKeySecret, …}`;
  - `Authentication:Schemes:Bearer:*`, written by `dotnet user-jwts` locally and meant for Cognito in Stage 2
    (ADR 0012).
- **Outside Development the app already:**
  - refuses unreviewed safety rules: all 7 rules are unreviewed today (`docs/safety-policy.md`);
  - refuses `Invitations:AllowUnverifiedEmail`;
  - hides OpenAPI.
- **Admin commands** (`init-table`, `seed`, `grant-admin`) run the API binary with arguments.
- **The web app:**
  - signs in with a pasted development token kept in `sessionStorage` (`web/src/session/session.ts`);
  - shows "Sign-in is not configured" outside `import.meta.env.DEV`;
  - calls `/api` relative to its own origin (Vite proxies it locally).
- **Tooling:** no AWS CLI and no CDK on the machine yet; Node and .NET are present.

## Goals / Non-Goals

**Goals:**
- One command to create or update the pilot after the owner's approval, and one to remove it. Everything
  checkable offline before that.
- The same application build as local; only configuration differs.
- About $0–3 a month in AWS while idle (ADR 0011).

**Non-Goals:**
- Custom domains, staging/production separation, CI/CD pipelines: a later change, on measured need.
- SnapStart or provisioned concurrency: only if the measured cold start needs it (ADR 0011).
- Moving local data to AWS: the pilot starts empty, and its demo business is set up through the admin page.

## Decisions

### H1. One CDK app in C#, one stack, data retained

- **Where:** `infra/DispatchAi.Infra` (a console project with `Amazon.CDK.Lib`), and `infra/DispatchAi.Infra.Tests`.
  The tests assert on the synthesized template with `Amazon.CDK.Assertions`: resources, IAM policies, no secret
  values, and the retained table.
- **One stack, `DispatchAiPilot`,** in `us-east-2` (H11; first planned as `us-east-1`).
- **The table** has `RemovalPolicy.RETAIN`, deletion protection and point-in-time recovery (a few cents a month at
  pilot size). `cdk destroy` therefore removes everything except the data. Deleting the table is a separate,
  documented owner step.
- **The CDK CLI:** `aws-cdk` pinned as a dev dependency in `infra/package.json` and run with `npx --no-install cdk`,
  as the repo's tool rule requires.
- *Alternatives considered:* two stacks (data and app) give the same retention with more cross-stack plumbing; SAM
  and Terraform were rejected by the owner.
- *Built in task 1.1:*
  - **Pinned versions** (each at least two weeks old on 2026-11-13): `Amazon.CDK.Lib` 2.275.0 (published 2026-10-26),
    `Constructs` 10.8.1 (2026-08-03), and the `aws-cdk` CLI 2.1146.1 (2026-10-22). The CLI's telemetry is off in
    `infra/cdk.json`.
  - **Where the tests live:** `tests/DispatchAi.Infra.Tests`, not `infra/`, so they inherit the repository's test
    settings.
  - **The key names** come from `DispatchTable`, the same constants as `init-table`.

### H2. The function

- **Build:** `dotnet publish src/DispatchAi.Api -c Release -r linux-arm64 --self-contained false
  -p:PublishReadyToRun=true`, packaged with `Code.FromAsset`. The workflows folder is already copied to the output.
- **Settings:** arm64, 1024 MB, 10 s timeout, reserved concurrency 20, `ASPNETCORE_ENVIRONMENT=Pilot`, logs kept
  14 days.
- **Runtime:** the managed .NET 10 runtime if Lambda offers it when built (checked in task 1.2). Otherwise
  `provided.al2023` with a self-contained publish, which the hosting package supports with the same code. The choice
  is recorded in this design when made.
- **Routes:**
  - API Gateway HTTP API, with a `$default` route to the function;
  - `/api/*` routes carry the JWT authorizer (H6);
  - `/webhooks/vapi` and `/health` are open at the gateway, and the webhook keeps its own secret check.
- *Built in task 1.2:*
  - **Runtime:** the managed `dotnet10` runtime. `Amazon.CDK.Lib` 2.275.0 has `Runtime.DOTNET_10`, so the
    `provided.al2023` fallback is not needed.
  - **Publish:** `cdk.json`'s `build` step publishes the API for linux-arm64 with ReadyToRun into
    `infra/artifacts/api`, which is git-ignored (about 20 MB).
  - **Data permissions:** exactly `GetItem`, `PutItem`, `UpdateItem`, `DeleteItem`, `Query` and
    `ConditionCheckItem` on the table and `index/*`. CDK's `GrantReadWriteData` also allowed `Scan`, batch calls
    and stream reads, which the app never uses. `TransactWriteItems` is authorized through the item actions it
    holds.
  - **The webhook address:** the function's `Vapi__PublicBaseUrl` is the API's own endpoint. There is no cycle:
    the API resource does not refer to the function, only its integration does.
  - **Calendar exception:** the gateway authorizer (task 1.3) leaves out `GET /api/calendar/callback`, Google's
    redirect after consent, which is anonymous by design (`CalendarApi`). It is checked by the app's own state.
- **Configuration:**
  - non-secrets in `appsettings.Pilot.json`, committed and holding no secrets;
  - the table name, Cognito issuer, client id and public URL come from environment variables set by the stack.

### H3. Secrets: SSM SecureString, by path, read at start

- **Names:** the owner creates the parameters under `/dispatch-ai/pilot/`, for example
  `/dispatch-ai/pilot/Vapi/WebhookSecret`, in the console or with the CLI.
  - CloudFormation cannot create SecureString values, which is the point: the stack never sees them.
  - The stack only grants read access to that path (`ssm:GetParametersByPath`, and `kms:Decrypt` through the AWS
    managed key).
- **Reading:** `Amazon.Extensions.Configuration.SystemsManager`, pinned, loads the path once at start into
  configuration (`/dispatch-ai/pilot/Vapi/WebhookSecret` → `Vapi:WebhookSecret`).
  - It runs only when `Ssm:Path` is set, so local runs and tests are unchanged.
  - About one API call per cold start.
- *Built in task 2.1:* a small loader of our own (`ParameterStoreConfiguration`) on the SSM client
  (`AWSSDK.SimpleSystemsManagement` 4.0.104.3, published 2026-10-12, on the `AWSSDK.Core` already in use) replaces
  `Amazon.Extensions.Configuration.SystemsManager`. That package calls AWS as soon as it is added, so it could not be
  tested offline. The loader reads every page with decryption and fails the start if SSM cannot be read. It logs only
  the count. `appsettings.Development.json` is left out of the published package.
- *Alternative considered:* Lambda environment variables. They are visible in the console and the template, so they
  were rejected for secrets. Secrets Manager costs $0.40 per secret a month, for no benefit here.

### H4. One address for the dashboard; the webhook on the API address

- **CloudFront** serves:
  - the web build from a private S3 bucket with Origin Access Control;
  - `/api/*` from the HTTP API, with no caching, and with `Authorization` and the query string forwarded.

  The dashboard keeps calling `/api` on its own origin, as locally, so no CORS rule is needed.
- **Vapi** calls the API Gateway `execute-api` address directly, which stays the same as long as the API is not
  recreated. That keeps CloudFront out of the call path.
- **Runtime settings:** the web app reads `/config.json` (Cognito domain, client id, redirect URLs), which the stack
  writes into the bucket at deploy. The same web build works for any stack, with no rebuild per environment.

*Built in task 1.3 (H4, H5, H6):*
- **Page routes:** the dashboard's own pages (`/menu`, `/join`) get `index.html` from a CloudFront Function on the
  website behaviour only. Distribution-wide error pages would also turn the API's real 403 and 404 into 200s, and a
  test forbids them.
- **One upload:** the web build and `config.json` go up together, so a new build's pruning never removes the
  config.
- **Deploy-time helpers:** CDK adds two Lambda functions of its own, one for the upload and one to empty the bucket
  on teardown. They run only during a deploy.
- **Deploy-time parameters:** `BudgetEmail`, `MonthlyBudgetUsd`, `SenderEmail` and `AuthDomainPrefix`. None is in
  the repository.
- **To verify on the first deploy (task 5.1):** that CloudFront's `AllViewerExceptHostHeader` origin request policy
  passes `Authorization` to the API. The template is right, but only a real request proves it.

### H5. Email: SES with one verified sender

- **The sender:** the stack creates an SES email identity for the owner's chosen sender address, and SES sends it a
  verification link. `Notifications:Sender=ses` and `Notifications:FromAddress` are set to it.
- **The function's access:** it may `ses:SendEmail` only from that identity.
- **The sandbox:** SES starts in the sandbox, so recipients must be verified too. For the demo, the kitchen address
  is an inbox the owner verifies. Production access is an owner request to AWS, outside this change.
- **Permission (task 1.3):** `ses:SendEmail` on `identity/*` with the condition `ses:FromAddress` = the sender. In
  the sandbox, SES also authorizes against the recipients' identities, so the resource cannot be only the sender's
  identity. The condition keeps the From address fixed.

### H6. Sign-in: Cognito Lite with the hosted page, ID token as bearer

- **The user pool:**
  - Lite tier, with sign-in by email;
  - email verified at sign-up;
  - self sign-up on, so an invited person can create an account from the join link. Without a membership an
    account sees nothing (ADR 0012);
  - optional TOTP MFA;
  - a Cognito domain prefix, free, for the hosted page;
  - **the classic hosted page** (`ManagedLoginVersion` 1). *Changed 2026-11-16:* the first plan used managed login
    (version 2) with Cognito's default branding, and the first deploy failed: Cognito refuses it for Lite ("not
    available for the LITE pricing tier"). Managed login needs Essentials, which costs per user beyond its free
    allowance; the classic page signs in the same way (the same `/oauth2/authorize` with PKCE), only plainer.
- **The app client:** public (no secret), with the authorization code grant and PKCE. `ExplicitAuthFlows` is only
  `ALLOW_REFRESH_TOKEN_AUTH` (task 1.3): left unset, Cognito would still allow password (SRP) and custom sign-in
  through its API with the public client id. Its callback is
  `https://<distribution>/auth/callback`, its sign-out URL `https://<distribution>/`, and its scopes `openid`,
  `email` and `profile`.
- **Why the ID token:**
  - it carries `email` and `email_verified`, which invitations need (tenant-onboarding);
  - its `aud` is the client id, so both the gateway authorizer and the app's `JwtBearer` can check the audience
    plainly.

  The access token carries neither.
- **The app's check:** in Pilot, `Authentication:Schemes:Bearer` has the Cognito issuer as its authority and the
  client id as its valid audience. `dotnet user-jwts` keys are not configured there, so development tokens fail
  (spec "A development token in the pilot").
- **The web app** gets a small hand-written PKCE flow with Web Crypto, and no new library:
  1. Generate the verifier and challenge.
  2. Redirect to `/oauth2/authorize`.
  3. Exchange the code at `/oauth2/token`.
  4. Keep the ID token in `sessionStorage`, as the development token is today.
  5. On a 401, send the person back through the hosted page; Cognito's own session cookie usually signs them in
     again without a password.
  6. Sign out clears the token and redirects to Cognito's `/logout`.

  No refresh token is stored, so there is no long-lived token in the browser.
- **Choosing the flow:** the development sign-in page stays for `import.meta.env.DEV`; a hosted build uses Cognito
  when `/config.json` names it.
- *Built in task 3.1:*
  - **The code:** `web/src/auth/hostedSignIn.ts` (config, PKCE, state, exchange, sign-out), `AuthCallbackPage` on
    `/auth/callback`, and the sign-in page's hosted variant.
  - **The return address:** it must be a path on the dashboard itself, so a sign-in never sends anyone to another
    site.
  - **One use only:** the pending sign-in is removed whatever happens, so a returned code cannot be used twice.
  - **Vitest at most 6 files at once:** found while verifying 3.1. With one per core (19 here), WSL starved the test
    workers and random timing checks failed, without this change as well.

### H7. The first admin and other owner steps

1. The owner signs in once on the hosted page.
2. They copy their user's `sub` from the Cognito console.
3. They run `grant-admin <sub>` locally against the pilot table, with AWS credentials from `aws configure sso` (the
   AWS CLI v2, installed by the owner) and `DynamoDb:TableName` set to the pilot table.

There is no admin endpoint in AWS for this. Everything after it (businesses, numbers, menus, invitations) goes
through the admin page as locally.

### H8. Measuring the cold start

- **What is measured:**
  - Lambda's `REPORT` lines give `Init Duration` on cold starts;
  - the gateway's access log gives the integration latency;
  - the assistant request already logs its handling time.
- **Where it is recorded:** `docs/aws-pilot.md` has the CloudWatch Logs Insights queries. The result from real calls
  is recorded in the tasks: p50 and p95 of the assistant request, cold and warm, against Vapi's 7.5 s.
- **If it is too slow:** SnapStart, which works with .NET on Lambda, decided from those numbers (ADR 0011).

### H9. Cost guard

- **Budget:** an AWS Budgets monthly budget (default $10, a stack parameter) emails the owner's address at 80% of
  actual spend and at 100% of forecast spend. The first two budgets are free.
- **No fixed-cost resources:** no VPC, NAT, load balancer or provisioned concurrency. The template tests assert that
  none exist.

### H10. Texts after A2P

`Messaging:Sender` stays unset in Pilot, so texts are recorded as "no sender" and not sent. To turn them on, the owner:
1. creates the Twilio parameters in SSM;
2. sets `/dispatch-ai/pilot/Messaging/Sender` to `twilio`;
3. redeploys, or waits for a cold start.

No code or stack change is needed. *Changed in task 4.1:* it was planned as a stack parameter, but the SSM loader
(task 2.1) already turns any parameter under the path into a setting, so a parameter does the same with less.

### H11. The region: us-east-2, set by the account (2026-11-16)

- **Found in task 0.2:** the pilot account is a member of an AWS Organization whose service control policy denies
  CloudFormation, Lambda, DynamoDB, Cognito, API Gateway, SSM and SES in `us-east-1`, and allows them in `us-east-2`.
  Checked with read-only calls in both regions. An organization policy is not worked around.
- **So:** `PilotStack.PilotRegion` is `us-east-2`; the sign-in page is `https://<prefix>.auth.us-east-2.amazoncognito.com`.
  Callers and the kitchen are not affected: Vapi calls the API over the internet, and CloudFront serves the
  dashboard from the edge.
- **The table's region is passed to the app** (`DynamoDb__Region` from the stack's region). The app's DynamoDB client
  takes its region from `DynamoDbOptions.Region`, whose default is `us-east-1`, so without it the hosted API would
  look for its table in the wrong region. SSM and SES clients use the function's own region (`AWS_REGION`).
- **The CLI:** `aws login` (console credentials, temporary and refreshed) instead of IAM Identity Center, which would
  need the organization's management account.

## Risks / Trade-offs

- **[The safety review blocks the first deploy]** It is meant to: the check exists so unreviewed emergency scripts
  never reach real callers. → It is the first owner task. Nothing else waits on it, as all build work is offline.
- **[A cold start is slower than Vapi allows]** → Mitigated by:
  - ReadyToRun;
  - no VPC;
  - a single SSM call;
  - the measurement in H8.

  SnapStart is the fallback.
- **[Anyone can create an account]** Self sign-up lets strangers create accounts. → They see nothing without a
  membership, Cognito Lite is free up to 10,000 monthly active users, and the budget alarm watches spend. Turning
  self sign-up off (admin-created accounts only) is a one-line change if abused.
- **[The ID token in session storage]** A cross-site script could read it. → The dashboard has no third-party
  scripts, tokens expire within an hour, and no refresh token is stored. This is the same exposure as today's
  development token.
- **[The SES sandbox]** Only verified recipients get email. → Fine for the demo. Real restaurants need the owner's
  production-access request first, which is documented.
- **[The address changes if the API is recreated]** → It is stable across deploys. `cdk destroy` and re-creation
  give a new address, which must then be updated in Vapi (documented). A custom domain later removes this.
- **[Teardown keeps data]** A stack destroy leaves the table, which is billed while it holds data (cents at pilot
  size). → Documented, with the separate command to delete it.

## Migration Plan

1. **Offline:** the CDK project, the API's Pilot configuration and SSM loading, the web Cognito flow, tests,
   `cdk synth`.
2. **Owner:** the safety review; the AWS account basics; the AWS CLI with SSO; the SSM parameters.
3. **Deploy:** the owner approves `cdk deploy`. The SES verification link and the first sign-in follow, then
   `grant-admin`.
4. **Set up:** the demo business through the admin page; the Vapi Server URL set to the `execute-api` webhook
   address; real calls with their timing recorded.

**Rollback:** redeploy the previous commit. `cdk destroy` removes the pilot and keeps the data, and the Vapi Server
URL can point back to a local tunnel at any time.
