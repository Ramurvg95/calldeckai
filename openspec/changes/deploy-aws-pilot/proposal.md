# Proposal

## Why

Real calls today run through the owner's laptop and a free Cloudflare quick tunnel. On 2026-11-12 and 2026-11-13
the tunnel dropped twice in the middle of real calls, while the laptop was idle. Each time, the assistant stopped
answering and the end-of-call report was lost. A demo for the manager, and A2P-registered texting, need a stable
address that does not depend on the laptop.

ADR 0011 already plans this as Stage 2, "the AWS pilot", at about $0–3 a month in AWS. This change carries it out.

## What Changes

- **Infrastructure as code (AWS CDK in C#, owner decision 2026-11-13):** a new project, `infra/DispatchAi.Infra`,
  that defines the whole pilot. It can be built and checked offline (`cdk synth`, unit tests on the template). It is
  created in AWS only by an owner-approved `cdk deploy`, and removed by `cdk destroy`, which is documented together
  with what it deletes.
- **The API on Lambda:**
  - one function (.NET 10, arm64, 1024 MB, 10 s timeout, reserved concurrency 20);
  - behind an API Gateway HTTP API, at its own `execute-api` address;
  - the same build as local, with `AddAWSLambdaHosting` already in place.
- **Data:** a DynamoDB table, on demand, with the same key schema, `GSI1` and TTL as `init-table`. It keeps its data
  when the stack is destroyed, unless the owner asks otherwise.
- **Secrets in SSM Parameter Store:**
  - the Vapi webhook secret, and the previous one during a rotation;
  - the Twilio credentials.

  They are stored as SecureString and read once when the function starts. They are never in the repository, the CDK
  code, the template or logs.
- **Hosted sign-in (owner decision):**
  - a Cognito user pool, Lite tier, with Cognito's hosted sign-in page;
  - the dashboard signs in through it (authorization code with PKCE) and sends the ID token to the API;
  - the API Gateway JWT authorizer and the app both check that token.

  The development token page stays for local work only.
- **The dashboard:**
  - the web build in a private S3 bucket, served by CloudFront at its own `*.cloudfront.net` address (owner
    decision: no custom domain yet);
  - CloudFront also passes `/api/*` to the API, so the dashboard and the API share one address.
- **Email and texts:**
  - kitchen emails and invitations through SES, from one verified sender. In the SES sandbox they go only to
    verified addresses; asking AWS for production access is an owner step;
  - texts through Twilio, switched on by one setting once A2P 10DLC is approved.
- **Running it:**
  - CloudWatch logs kept 14 days;
  - an AWS Budgets alarm;
  - the first platform admin set up with `grant-admin`, run by the owner against the AWS table;
  - the Vapi number's Server URL set once to the stable API address;
  - the cold start measured, with real calls' p50 and p95 recorded against Vapi's 7.5 s limit for the assistant
    request.
- **Prerequisite (owner):**
  - The 7 safety rules have no review yet (`docs/safety-policy.md`), and outside Development the app refuses to
    start until each has `review.reviewedBy` and `review.reviewedOn`. That check stays. The owner's review comes
    before the first deploy.
  - **BREAKING** for nothing that exists today: the check was always meant to apply here.

## Capabilities

### New Capabilities

- `cloud-hosting`: how the platform runs in AWS. It covers:
  - the stable addresses;
  - the secrets kept out of code and logs;
  - the safety-review gate at startup;
  - least privilege;
  - the cost limits;
  - the data kept on teardown;
  - measured cold starts.
- `hosted-sign-in`: how people sign in to the hosted dashboard. It covers:
  - Cognito's hosted page;
  - tokens checked twice;
  - development tokens refused in AWS;
  - signing out.

### Modified Capabilities

None. The existing behaviour (tenancy, calls, orders, alerts) is unchanged; only where it runs changes.

## Impact

- **New:**
  - `infra/DispatchAi.Infra` (CDK app in C#) with its own tests;
  - the `aws-cdk` CLI, pinned, run through `npx --no-install` from a pinned dev dependency;
  - `Amazon.Extensions.Configuration.SystemsManager` (pinned) for SSM;
  - possibly `Amazon.CDK.Lib`.
- **API:**
  - configuration for AWS: an environment `Pilot`, with the SSM prefix, the table name and the Cognito issuer and
    audience;
  - no change to tenancy or tools.
- **Web:** a Cognito sign-in path (redirect, code exchange with PKCE, token in session storage, sign-out), chosen at
  build time. The development sign-in page is unchanged locally.
- **Docs:**
  - `docs/aws-pilot.md`: deploy, secrets, first admin, Vapi set-up, costs, teardown;
  - ADR 0011 consequences updated;
  - `docs/local-development.md` points to it.
- **AWS (owner-approved only):**
  - creates the stack resources in one region (`us-east-2`, the region the account's organization allows; design H11), with an expected cost of about $0–3 a month in AWS
    while idle;
  - Vapi and Twilio usage are billed as today.
- **Owner steps:**
  - the safety review;
  - the AWS account basics (MFA, a budget);
  - verifying the SES sender and test recipients;
  - creating the SSM secrets;
  - approving each `cdk deploy`;
  - setting the Vapi Server URL;
  - the real calls.
