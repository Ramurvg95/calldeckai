# AWS pilot

How to run Dispatch AI in AWS (Stage 2 of [ADR 0011](adr/0011-hosting-strategy.md), change `deploy-aws-pilot`). The
whole pilot is code in `infra/` (AWS CDK in C#). It can be built and checked without an AWS account. Nothing is
created in AWS until you run `cdk deploy` yourself.

**Why:** real calls then no longer depend on your laptop and a quick tunnel, which dropped twice during real calls in
November 2026.

## What it creates

One CloudFormation stack, `DispatchAiPilot`, in `us-east-2` (Ohio). The account's AWS Organization allows only that
region, so keep the console's region menu on **US East (Ohio)**:

| Part | What it is | Kept by `cdk destroy`? |
|---|---|---|
| **API** | One Lambda function (.NET 10, arm64, 1024 MB, 10 s, at most 20 at once) behind an API Gateway HTTP API. Logs are kept 14 days. | No |
| **Data** | The DynamoDB table: same keys, `GSI1` and TTL as `init-table`; on demand, deletion protection, point-in-time recovery. | **Yes** |
| **Sign-in** | A Cognito user pool (Lite), Cognito's sign-in page, and the dashboard's app client. | **Yes** (members are linked to its user ids) |
| **Dashboard** | The web build in a private S3 bucket, served by CloudFront. `/api/*` goes to the API, never cached. | No |
| **Email** | An SES identity for your sender address. | No |
| **Cost guard** | A monthly AWS budget that emails you at 80% of actual and 100% of forecast spend. | No |

**Secrets** are not in the stack. You create them in SSM Parameter Store (below), and the function reads them once
when it starts.

**Cost:** about **$0–3 a month in AWS** at pilot volume, with nothing billed while idle except storage measured in
cents. The line items and their sources are in [cost-assumptions.md](cost-assumptions.md) ("Stage 2" and "Pilot
estimate"). Vapi minutes and Twilio texts are billed as today.

- **CDK's own resources:** `cdk bootstrap` also creates a small `CDKToolkit` stack (an S3 bucket and roles for
  deployments), which costs cents.
- **CloudFront:** the estimate assumes CloudFront's Free flat-rate plan. Check the plan in the CloudFront console
  after the first deploy.

## Before the first deploy (owner)

1. **The safety review (task 0.1).** Outside Development the app refuses to start while any safety rule lacks
   `review.reviewedBy` and `review.reviewedOn` ([safety-policy.md](safety-policy.md)). Review the 7 rules, ideally
   with a licensed professional, and record each review in `workflows/safety-rules.v1.json`. Nothing else in this
   guide works until this is done.
2. **The AWS account (task 0.2):**
   - **Root user:** MFA on, and no access keys.
   - **Your own sign-in:** a console user that is not root (the pilot account has one, through the organization).
   - **The AWS CLI:** install the AWS CLI v2 in WSL, sign in to the console in your browser, then run
     `aws login --remote --profile dispatch-pilot --region us-east-2` and paste the link and code across. It stores
     temporary credentials that refresh themselves: no access keys. Run it again when they expire.
   - **Check it works:** `aws sts get-caller-identity --profile dispatch-pilot` should show your user. Keep the
     account id to yourself.
   - **Free tier:** note the account's free-tier plan under **Billing → Free Tier**
     ([cost-assumptions.md](cost-assumptions.md)).
3. **Choose three values,** passed to `cdk deploy`:
   - **Budget email:** where the budget alarm goes.
   - **Sender email:** the address kitchen emails and invitations come from. SES emails it a verification link.
   - **Sign-in page prefix:** your sign-in page becomes `https://<prefix>.auth.us-east-2.amazoncognito.com`. It must
     be unique across AWS, in lower case, for example `dispatch-ai-pilot-<your initials>`.

## The secrets (SSM Parameter Store)

Create these as **SecureString** parameters. The names map to settings: `/dispatch-ai/pilot/Vapi/WebhookSecret` is
the setting `Vapi:WebhookSecret`.

| Parameter | What | When |
|---|---|---|
| `/dispatch-ai/pilot/Vapi/WebhookSecret` | The Vapi webhook secret, as in your User Secrets. The Vapi credential must use the same value. | Before the first deploy |
| `/dispatch-ai/pilot/Vapi/PreviousWebhookSecret` | The old secret, only while rotating | During a rotation |
| `/dispatch-ai/pilot/Messaging/Twilio/AccountSid`, `.../ApiKeySid`, `.../ApiKeySecret`, `.../From` | Twilio credentials and sending number | After A2P approval |
| `/dispatch-ai/pilot/Messaging/Telnyx/ApiKey` (SecureString), `.../From` (the toll-free number, E.164), `.../MessagingProfileId` (optional) | Telnyx instead of Twilio (telnyx-texts) | After toll-free verification |
| `/dispatch-ai/pilot/Messaging/Sender` | `twilio` or `telnyx` (a String is fine): turns texts on | After A2P or toll-free approval |
| `/dispatch-ai/pilot/Calendar/Google/ClientId`, `.../ClientSecret` | Only if Google Calendar is used | Later |

**Without putting the value in your shell history or on screen:**

```bash
read -rs -p "Value: " VALUE && echo
aws ssm put-parameter --profile dispatch-pilot --region us-east-2 \
  --name /dispatch-ai/pilot/Vapi/WebhookSecret --type SecureString --value "$VALUE" --overwrite
unset VALUE
```

**After changing a parameter:** the function reads parameters only when it starts. Redeploy, or wait for its next
cold start.

**Never paste a secret into chat, an issue, a commit or a screenshot.**

## Deploy

**Run from WSL, in the repository:**

```bash
cd infra
npm ci                                   # the pinned CDK CLI
npx --no-install cdk synth               # offline: builds the API and the web app, writes the template
npx --no-install cdk bootstrap --profile dispatch-pilot aws://<account-id>/us-east-2   # once per account
npx --no-install cdk deploy DispatchAiPilot --profile dispatch-pilot \
  --parameters BudgetEmail=<you@example.com> \
  --parameters SenderEmail=<orders@example.com> \
  --parameters AuthDomainPrefix=<dispatch-ai-pilot-xx>
```

`cdk synth` and `cdk deploy` first publish the API for linux-arm64, build the web app and build the company website
(`infra/cdk.json`, `build`). Always name the stack: the app can define a second stack, `DispatchAiSite` (the company
website, see [Company website](#company-website)), and `cdk deploy` without a name then
stops with an error asking which one. The deploy shows the IAM changes and asks before applying them. Read them.

**The outputs:**

| Output | Used for |
|---|---|
| `WebhookUrl` | Vapi: the phone number's Server URL |
| `DashboardUrl` | The dashboard, at `https://xxxx.cloudfront.net` |
| `UserPoolId` | Finding your user's `sub` for `grant-admin` |
| `TableName` | `grant-admin` against the pilot table |

**First checks** (task 5.1), from any terminal:

```bash
curl -s https://<api-id>.execute-api.us-east-2.amazonaws.com/health                 # Healthy
curl -s -o /dev/null -w "%{http_code}\n" -X POST <WebhookUrl> -d '{}'               # 401: no secret
curl -s -o /dev/null -w "%{http_code}\n" <DashboardUrl>/api/me                      # 401: no token
```

## The first admin and SES (owner)

1. **SES:** open the verification email SES sent to your sender address and confirm it. SES starts in its
   **sandbox**, so it sends only to verified addresses. In the SES console, **Identities → Create identity**, verify
   each inbox you will send to, for example the test kitchen address. Real restaurants need **production access**:
   **SES → Account dashboard → Request production access**.
2. **Your account:** open the `DashboardUrl` and choose **Sign in**. On Cognito's page create your account (your
   email is verified with a code) and sign in. The dashboard will say you are not a member of a business yet.
3. **Your `sub`:** in the Cognito console, open the user pool from the `UserPoolId` output, then **Users**, then your
   user. Copy the **sub** (a UUID). It is not a secret.
4. **Make yourself the platform admin.** The admin commands run only in the Development environment, so run it
   locally, pointed at the pilot table (an empty `ServiceUrl` means real DynamoDB, not DynamoDB Local):

   ```bash
   cd ~/src/dispatch-ai     # the repository root, not infra/
   eval "$(aws configure export-credentials --profile dispatch-pilot --format env)"
   AWS_REGION=us-east-2 dotnet run --project src/DispatchAi.Api -- \
     grant-admin <sub> --DynamoDb:ServiceUrl= --DynamoDb:Region=us-east-2 --DynamoDb:TableName=<TableName>
   unset AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_SESSION_TOKEN AWS_CREDENTIAL_EXPIRATION
   ```

   The .NET SDK cannot read `aws login` credentials itself (that needs the `AWSSDK.Signin` package, which the app
   does not include), so the CLI hands it temporary ones through the environment, without printing them.

5. **Check:** reload the dashboard. **Admin** appears, and from there you create businesses, numbers, menus and
   invitations as locally.

## Vapi

On **Phone Numbers → your number**:
- set the **Server URL** to the `WebhookUrl` output;
- keep the **Authorization Credential** you already use ([local-development.md](local-development.md), "Pointing
  Vapi at the tunnel"), with the same secret as `/dispatch-ai/pilot/Vapi/WebhookSecret`;
- leave **Assistant** empty.

The address stays the same across deploys. It changes only if the stack is destroyed and created again.

## Measuring the cold start (task 5.3)

Vapi waits 7.5 s for the answer to an assistant request. In **CloudWatch → Logs Insights**, choose the function's log
group, then:

```text
# Cold starts: how long the function took to start (Init Duration), and the whole first request
filter @type = "REPORT" and ispresent(@initDuration)
| stats count(*) as coldStarts, pct(@initDuration, 50) as initP50, pct(@initDuration, 95) as initP95,
        pct(@duration, 50) as firstRequestP50, pct(@duration, 95) as firstRequestP95

# Every request, warm included
filter @type = "REPORT"
| stats pct(@duration, 50) as p50, pct(@duration, 95) as p95, max(@duration) as slowest
```

Record cold and warm p50 and p95 in the change's task 5.3. If a cold assistant request comes close to 7.5 s,
SnapStart is the next step (ADR 0011), decided from these numbers.

## Turning texts on (after A2P)

1. Create the Twilio parameters above.
2. Set `/dispatch-ai/pilot/Messaging/Sender` to `twilio`.
3. Redeploy, or wait for a cold start. No code or stack change is needed.

## Updating and tearing down

- **Update:** pull the code, then run `npx --no-install cdk deploy DispatchAiPilot` with the same `--parameters`. Data, accounts and
  addresses stay.
- **Roll back:** check out the previous commit and deploy it.
- **Tear down:** run `npx --no-install cdk destroy DispatchAiPilot --profile dispatch-pilot`. This removes the function, the API, the
  dashboard and its bucket, the SES identity and the budget.

  It **keeps the data table and the user pool**, both of which have deletion protection. Deleting them is a
  deliberate extra step: turn deletion protection off in the console, then delete. The table's data cannot be
  recovered afterwards.

  A new stack afterwards gets a new `WebhookUrl` and `DashboardUrl`, so update Vapi.
- **Back to local:** you can point Vapi's Server URL at a local tunnel again at any time
  ([local-development.md](local-development.md), section 7).

## What is checked offline

- `tests/DispatchAi.Infra.Tests`: the template (permissions, routes, the token check, the private bucket, no secret
  values, nothing billed while idle, and what `cdk destroy` keeps).
- `PilotEnvironmentTests`: the app in the Pilot environment (development tokens and settings refused).
- `ParameterStoreConfigurationTests`: the SSM loader.
- The web tests: hosted sign-in.

**What only a deploy can show:**
- that CloudFront passes the token to the API;
- the cold start;
- SES and Cognito email delivery.

Tasks 5.1–5.3 check these.

## Company website

The public website carriers review before approving business texting (OpenSpec change `company-website`): Home,
Privacy Policy, SMS Terms and Contact, in its own stack, `DispatchAiSite`, in us-east-2. It is separate from the pilot,
so deploying or removing one never touches the other. See [website/README.md](../website/README.md) for the pages and
what carriers check.

**The details.** Copy `website/site.config.example.json` to `website/site.config.json` (git-ignored) and fill in the
brand, legal name, domain, an email on that domain, phone and address. `node website/build.mjs` refuses a missing
detail or an email on another domain.

**When the stack exists.** `cdk ls` lists `DispatchAiSite` only when the website was built from the real details, or
with `-c sitePreview=true`. The example details (a fake address) are never deployed by accident: otherwise the app
prints why it left the website out.

**Preview on the CloudFront address** (no domain needed; shows the example details publicly):

```bash
cd infra
npx --no-install cdk deploy DispatchAiSite --profile dispatch-pilot -c sitePreview=true
```

The output `SiteUrl` is the address. Short addresses work (`/privacy`, `/sms-terms`, `/contact`); unknown addresses
show the not-found page with status 404.

**With the domain** (once bought):

1. Request the certificate in **us-east-1** (CloudFront accepts only those; the organization's policy blocks
   CloudFormation there, so it is made once with the CLI):
   `aws acm request-certificate --region us-east-1 --profile dispatch-pilot --domain-name <domain>
   --subject-alternative-names www.<domain> --validation-method DNS`.
2. Fill `website/site.config.json` with the real details, then deploy with
   `-c siteDomain=<domain> -c siteCertificateArn=<arn>`. The stack creates the Route 53 zone (kept when the stack is
   removed, $0.50 a month) and the records for the domain and `www`; `www` redirects to the plain domain.
3. Validate the certificate first through the registrar's DNS (add its two CNAMEs at Hostinger) and wait for Issued:
   the deploy with the domain only succeeds once it is issued.
4. Put the domain's other records in `website/dns.json`: the mailbox's (MX, SPF, DMARC, DKIM, mail-app setup) and the
   certificate's two validation CNAMEs (ACM needs them again at each renewal). The deploy creates them in the zone and
   refuses a mistake before changing anything.
5. Before moving the name servers, check that the new zone answers like the old DNS (ask one of the four Route 53
   servers directly). Then set the four `NameServers` from the output at the registrar (Hostinger). Email keeps working
   because the same records answer from both.

**Cost:** a few cents a month for the bucket and CloudFront at this traffic; the hosted zone is $0.50 a month.
**Remove:** `npx --no-install cdk destroy DispatchAiSite --profile dispatch-pilot` (the hosted zone stays).


## Email from the company domain (domain-email)

SES starts in its sandbox: mail reaches only verified addresses, 200 a day. To send to every restaurant's inbox, send
from the verified company domain and request production access.

1. **Verify the domain.** Deploy the website stack with the domain (see [Company website](#company-website)): it
   creates the SES identity `calldeckai.com` with Easy DKIM and its three DKIM records in the Route 53 zone. Wait until
   `aws sesv2 get-email-identity --email-identity calldeckai.com --region us-east-2` shows `VerifiedForSendingStatus:
   true` (minutes to a few hours).
2. **Switch the sender.** Deploy the pilot with the address on the domain and the flag that skips the address identity:
   `npx --no-install cdk deploy DispatchAiPilot --profile dispatch-pilot -c senderOnVerifiedDomain=true --parameters
   SenderEmail=notifications@<domain>`. This removes the old single-address identity. Nobody needs to receive
   mail at notifications@: replies are not expected (a Hostinger alias can forward it to support@ if wanted).
3. **Request production access** (owner, console): SES in us-east-2, Account dashboard, Request production access.
   Mail type **Transactional**; website **https://calldeckai.com**; use case, for example:

   > Calldeck AI (Celestial AI LLC) is an AI phone receptionist for restaurants and local businesses. We send
   > transactional email only, from notifications@<domain>: new-order and changed-order alerts to the
   > restaurant's own staff inbox, callback requests from their callers, and invitations for staff to join their
   > business's dashboard. Recipients are the business's staff addresses, entered by the business owner in our
   > dashboard. No marketing, no purchased lists. Volume is low: about 20 to 300 emails a day per business. We use
   > SES's account-level suppression list for bounces and complaints, and a business can change or remove its alert
   > addresses at any time in its settings.

   AWS usually answers within a day. Until then, the sandbox limits stay.
