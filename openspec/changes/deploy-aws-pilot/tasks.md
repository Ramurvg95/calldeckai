# Tasks

Nothing here creates, changes or exposes anything in AWS except the tasks marked **AWS (owner-approved)**. Groups 1–4
run offline: `dotnet build` (0 warnings), `dotnet test`, the web gate and `npx --no-install cdk synth` with no AWS
credentials. New packages are pinned to versions at least two weeks old, recorded in design.md. Each behaviour's test
is shown to fail with the code broken on purpose, then the code restored.

## 0. Owner prerequisites (can run alongside groups 1–4)

- [x] 0.1 **Owner:** review the 7 safety rules (`docs/safety-policy.md`), ideally with a licensed professional, and
  give each `review.reviewedBy` and `review.reviewedOn` in `workflows/safety-rules.v1.json`. Verify: the API starts
  with `ASPNETCORE_ENVIRONMENT=Pilot` locally; the existing "unreviewed rules block startup" test still passes.
  - Recorded 2026-11-13: the owner reviewed all seven scripts with a licensed professional; they were approved as
    written. Each rule has `reviewedBy` "owner + licensed professional" (a role, as the repository is public) and
    `reviewedOn` 2026-11-13. `docs/safety-policy.md` is updated.

    The tests that used the shipped file as their unreviewed example now make an unreviewed copy. The block is still
    proven for Staging, Production and Pilot. New tests: "all shipped rules reviewed", and "the reviewed rules start
    in Production and Pilot".

    Break proof: one rule's review removed fails both. The published app starts in Pilot with the shipped rules
    (`/health` 200).
- [ ] 0.2 **Owner:** AWS account basics: root user with MFA and no access keys; an IAM Identity Center user for
  yourself; the AWS CLI v2 installed and `aws configure sso` done; region `us-east-1`; the sender email address
  chosen for SES. Verify: `aws sts get-caller-identity` shows your user (run by you; the account id is not pasted in
  chat).
  - *2026-11-16, as done:* AWS CLI 2.39.3 installed in `~/.local` (signature checked). `aws login --remote --profile
    dispatch-pilot` instead of Identity Center (design H11); `get-caller-identity`: `assumed-role/AccountFullAccessRole/…`.
    The account's organization allows only `us-east-2` (read-only calls: CloudFormation, Lambda, DynamoDB, Cognito,
    API Gateway, SSM and SES denied in `us-east-1`, allowed in `us-east-2`), so the pilot moves there (H11). Still
    open: root MFA (the owner chose later; before task 5.1), the root access key check, the sender email.

## 1. Infrastructure as code (offline)

- [x] 1.1 Create `infra/DispatchAi.Infra` and `tests/DispatchAi.Infra.Tests` (H1) with `aws-cdk` pinned in
  `infra/package.json`: the stack `DispatchAiPilot`, the table (same keys, `GSI1` and TTL as `init-table`,
  on-demand, retained, deletion protection, point-in-time recovery) and the budget alarm (H9). Verify: template tests
  for the table schema and its retention, the budget, and the absence of a VPC, NAT gateway and load balancer;
  `cdk synth` with no credentials; break proof (the retention removed).
- [x] 1.2 Add the function and the HTTP API (H2): the publish step, the runtime choice recorded in design.md, the
  settings, logs kept 14 days, routes, and least-privilege IAM (the one table and index, the `/dispatch-ai/pilot/`
  parameters, logs). *Moved to 1.3, as they need its resources: the JWT authorizer on `/api/*` (except the calendar
  callback) and sending from the SES identity.* Verify: template tests for each
  permission and for nothing wider (no `*` resource on DynamoDB or SSM), the authorizer only on `/api/*`, the
  environment holding no secret values; break proofs.
- [x] 1.3 Add Cognito, the SES identity, and the website (H4, H5, H6): the user pool and the PKCE app client with the
  CloudFront callback URLs, the JWT authorizer on `/api/*` except `GET /api/calendar/callback`, the function's
  permission to send from the SES identity only, the private bucket with OAC, the distribution with `/api/*` to the API uncached, and
  `/config.json` written at deploy. Verify: template tests for the public client with no secret, the code grant
  only, the bucket not public, `/api/*` uncached with `Authorization` forwarded, `config.json` holding no secret;
  break proofs.

## 2. The API in the pilot (offline)

- [x] 2.1 Add the `Pilot` environment (H2, H3): `appsettings.Pilot.json` (SES sender, Cognito authority and audience
  from the environment, no development settings), loading `/dispatch-ai/pilot/` from SSM when `Ssm:Path` is set.
  Verify: tests that local runs and tests do not call SSM; that SSM names map to configuration keys (with a fake
  provider); that in Pilot a `user-jwts` token is refused (401) and a token with the configured issuer and audience
  is accepted; the Lambda tests pass with `Pilot`; break proofs.

## 3. The dashboard's hosted sign-in (offline)

- [x] 3.1 Add the Cognito sign-in (H6): `/config.json` read at start, the PKCE redirect and code exchange on
  `/auth/callback`, the ID token in `sessionStorage`, a 401 sending the person back through sign-in (returning to the
  page they were on, the join link included), sign-out through Cognito's `/logout`. The development sign-in page is
  unchanged in `npm run dev`. Verify: Vitest tests for each step (with a fake token endpoint), the state and
  verifier checked on return, a mismatched state refused, the accessibility test for the callback and sign-in
  pages; the web gate; break proofs.

## 4. Docs and the offline gate

- [x] 4.1 Write `docs/aws-pilot.md`: what is created and what it costs, the owner steps in order, the SSM parameter
  names, deploy, the first admin (H7), the Vapi set-up, the Logs Insights queries for the cold start (H8), switching
  texts on (H10), and teardown with what it keeps. Update ADR 0011's consequences and `docs/local-development.md`.
  Verify: the full gate (`dotnet build`, `dotnet test`, the web gate, `cdk synth`, `openspec validate
  deploy-aws-pilot`) passes, with results recorded here.
  - Recorded 2026-11-13 (offline, no AWS credentials on the machine):
    - `dotnet build` (0 warnings) and 1562 .NET tests pass, the infrastructure template tests included;
    - the web gate passes: lint, 247 Vitest tests, and the build with its secret scan;
    - `cdk synth` works;
    - `openspec validate` passes.

    The guide's `grant-admin` line was run with no credentials. It went to real AWS (it failed on credentials), not
    to DynamoDB Local, as intended.

## 5. Going live (AWS, owner-approved)

- [x] 5.1 **Owner:** create the SSM SecureString parameters (the Vapi webhook secret, the Twilio credentials for
  later). **AWS (owner-approved):** `cdk bootstrap` and the first `cdk deploy`. Verify: the stack outputs (the
  `execute-api` webhook address, the dashboard address); `/health` answers 200 through both; a webhook without the
  secret gets 401; a `user-jwts` token gets 401 at `/api/me`.
  - *2026-11-16, done in us-east-2:* `/dispatch-ai/pilot/Vapi/WebhookSecret` stored from User Secrets (44 characters,
    read back equal; never printed). `cdk bootstrap` passed. The first deploy failed on the sign-in page (managed login
    is not available on Lite) and rolled back; the empty retained table and user pool were deleted with the owner's
    approval, the page changed to the classic one (design H6), and the second deploy completed in 251 s. Results:
    `/health` on the `execute-api` address 200 "Healthy" (2.0 s cold, 0.17 s warm); the dashboard address serves the
    app (`/`, `/orders` 200, `config.json` with `auth`) and forwards only `/api/*`, so `/health` there is the app's
    page, as H4 intends; the webhook without the secret 401; a `user-jwts` token 401 at `/api/me` through both
    addresses; SES identity pending verification; budget `dispatch-ai-pilot` at $10. The Twilio parameters wait for A2P.
- [ ] 5.2 **Owner:** confirm the SES verification email, verify the test kitchen inbox, sign in once on the hosted
  page, then run `grant-admin <sub>` against the pilot table (H7). Verify: the admin page opens in the hosted
  dashboard; an invitation email arrives at a verified inbox and its link signs the invited person in to the join
  page; sign-out asks for the password again.
  - *2026-11-16/17, in progress:* the sender (agentsinfinite2@gmail.com) is verified (SES `SUCCESS`; account still in
    the sandbox, 200/day, verified recipients only). The owner signed up on the classic hosted page; `grant-admin` ran
    against the pilot table (the .NET SDK cannot read `aws login` credentials, so the CLI exports temporary ones:
    `aws configure export-credentials`; guide updated). The admin page opened. An invitation (owner, to the verified
    inbox) arrived and its link joined the business. Still open: sign-out asking for the password again.
- [ ] 5.3 **Owner:** set up Hyderabadi House in the hosted admin page (menu import, ordering settings, the Vapi
  number), set the Vapi Server URL to the `execute-api` webhook address, and make two real order calls, one after at
  least an hour without calls. Verify, recorded here: both calls complete with the order email; the assistant
  request's cold and warm times (p50/p95) against Vapi's 7.5 s; the AWS cost after a week.
  - *2026-11-16, first call:* Hyderabadi House set up in the hosted admin page (restaurant, America/Chicago, menu
    imported and published as version 1, ordering on, 8.25% tax, the Vapi number). Vapi's Server URL now points at
    the `execute-api` webhook. A real order call completed: order I-101 placed in 290 ms, the kitchen email sent, the
    confirmation text skipped (`no_sender`, before A2P); no errors. 30 requests: one cold start, 1.1 s init + 0.9 s
    handler = 2.0 s (Vapi allows 7.5 s); p50 66 ms, p95 313 ms, max 859 ms. Still open: the call after an hour
    without calls, and the cost after a week. Hours and greeting were not saved in Settings (only ordering and
    emails); to recheck.

## Workflow follow-up

- Archive this change after task 5.3. A custom domain, SES production access and SnapStart (if the measurements need
  it) are separate changes.
