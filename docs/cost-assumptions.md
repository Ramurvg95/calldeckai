# Cost and eligibility assumptions

What the system costs to run, per service, and which figures have been checked. Prices are **us-east-1** in USD.
Re-check every item marked **unverified** before Stage 2 (`deploy-aws-pilot`), and update the "Verified" date
whenever you re-check a price.

**How to read the tables**

- **Ongoing price** is what you pay once any free allowance is used up or has expired.
- **Free tier / credits** is listed separately, because it depends on the account (see the next section).
- **Fixed?** means the item costs money every month even with zero traffic.
- **Verified** is the date the price was read from the source. **Unverified** means it comes from memory, a
  third-party site, or a page section that did not load.

## AWS account plan: check this first

AWS currently describes two different free offers, and which one applies depends on the account:

- **New accounts (from 2025-07-15):** a *Free plan* with up to **$200 in credits**, available for **6 months** after
  account creation (aws.amazon.com/free, verified 2026-10-27; repeated on the Secrets Manager pricing page,
  verified 2026-10-28).
- **Older accounts:** the legacy *12-month free tier*, with per-service allowances (some service pages still describe
  this, for example API Gateway and RDS).

Some allowances are **always free** regardless of plan (for example Cognito's 10,000 MAUs). **Owner action:** open
**Billing → Free Tier** in the AWS console before Stage 2 and note which plan the account is on. The pilot estimate
below assumes **no free tier at all**, so it holds either way.

## Stage 1: local development (this change)

| Item | Ongoing price | Free tier / credits | Fixed? | Source | Verified |
|---|---|---|---|---|---|
| AWS (any service) | $0. Nothing in Stage 1 uses AWS. | n/a | No | Design D11 | n/a |
| DynamoDB Local | $0 (free download, runs on your machine) | n/a | No | AWS DynamoDB Local docs | 2026-10-27 |
| Development tunnel (Cloudflare quick tunnel, chosen in task 6.1) | $0: quick tunnels need no Cloudflare account or payment method | n/a | No | Used in practice | 2026-10-30 to 2026-11-05 (used without an account; the pricing page was not checked) |
| Vapi live test calls | See the Vapi table: per minute | $5 credit for new accounts | No | vapi.ai/pricing | 2026-10-27 |

## Stage 2: AWS pilot line items

| Service | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Lambda: requests | per 1M requests | $0.20 | 1M requests/month; the page does not say whether this is always free or plan-dependent. Not applied to provisioned concurrency. | No | aws.amazon.com/lambda/pricing | 2026-10-28 |
| Lambda: duration, x86 | per GB-second | $0.0000166667 | 400,000 GB-s/month (same caveat) | No | aws.amazon.com/lambda/pricing | 2026-10-28 |
| Lambda: duration, arm64 (planned) | per GB-second | About 20% lower than x86 | Same as x86 | No | aws.amazon.com/lambda/pricing (Arm table did not load) | **Unverified** |
| API Gateway HTTP API | per 1M requests | $1.00 (first tier) | 1M requests/month for 12 months (legacy free tier) | No | aws.amazon.com/api-gateway/pricing | 2026-10-27 |
| DynamoDB on-demand: reads | per 1M read request units | $0.125 | Whether the request free tier applies to on-demand is **not confirmed** (the page ties it to provisioned capacity) | No | aws.amazon.com/dynamodb/pricing/on-demand | 2026-10-27 |
| DynamoDB on-demand: writes | per 1M write request units | $0.625 | Same as reads | No | same | 2026-10-27 |
| DynamoDB storage | per GB-month | $0.25 | First 25 GB/month free (applies to on-demand) | No (storage-based; pennies at MBs) | same | 2026-10-27 |
| DynamoDB point-in-time recovery | per GB-month | $0.20 | None stated | No (storage-based) | same (pricing example) | 2026-10-27 |
| SSM Parameter Store, standard parameter | per parameter / per API call | $0 at standard throughput. Higher throughput, if enabled: $0.05 per 10,000 API interactions. | n/a | No | aws.amazon.com/systems-manager/pricing | 2026-10-28 |
| KMS for the SecureString parameter (AWS-managed key `aws/ssm`) | per key / per 10,000 requests | $0 for the AWS-managed key; about $0.03 per 10,000 requests | About 20,000 requests/month | No | aws.amazon.com/kms/pricing | **Unverified** (from memory; the SSM page does not mention KMS) |
| Cognito user pool, Lite tier | per monthly active user (MAU) | $0.0055/MAU above the free tier (first 90,000 billed MAUs) | 10,000 MAUs/month, **always free** (does not expire after 12 months) | No | aws.amazon.com/cognito/pricing | 2026-10-28 |
| CloudFront (dashboard hosting) | per month, flat-rate plan | $0 on the Free flat-rate plan (1M requests and 100 GB data transfer per month allowance) | Free plan itself | No | aws.amazon.com/cloudfront/pricing | 2026-10-28. Pay-as-you-go rates are on another page and **unverified**. |
| S3 (dashboard static files) | per GB-month and per request | About $0.023/GB-month; the dashboard is a few MB | Plan-dependent | No | aws.amazon.com/s3/pricing | **Unverified** (from memory) |
| CloudWatch Logs | per GB ingested / per GB-month stored | Example rate $0.50/GB ingested; storage rate not stated in the page text | 5 GB/month of data (ingestion, archive storage and Logs Insights scans) | No | aws.amazon.com/cloudwatch/pricing | **Unverified** for us-east-1: the page shows these as examples only |
| CloudWatch alarms (3 planned) | per standard-resolution alarm metric per month | Example rate $0.10 | 10 alarm metrics/month | Yes, if above the free 10 (about $0.30/mo for 3) | same | **Unverified** for us-east-1 (example rate) |

### Pilot architecture: what is deliberately excluded

The Stage 2 pilot contains **no** NAT gateway, load balancer, EC2 or ECS compute, provisioned concurrency, VPC or
always-on database instance (design D11, platform-operations spec). None of these has a documented requirement. Their
prices are listed so the cost of adding one is visible:

| Excluded item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| NAT gateway | per hour + per GB processed | $0.045/h (≈ $33/mo) + $0.045/GB | None; plan credits only | **Yes** | aws.amazon.com/vpc/pricing (Ohio example) | 2026-10-27 |
| Interface VPC endpoint (for SSM, Cognito from a VPC) | per hour per AZ | $0.01/h (≈ $7.30/mo each per AZ) | None; plan credits only | **Yes** | aws.amazon.com/privatelink/pricing | 2026-10-27 |
| Public IPv4 address | per hour | $0.005/h (≈ $3.65/mo) | Not checked | **Yes** | aws.amazon.com/vpc/pricing | 2026-10-27 (price); free tier **unverified** |
| Lambda provisioned concurrency | per GB-second configured | $0.0000041667 | None: the Lambda free tier does not apply to it | **Yes** | aws.amazon.com/lambda/pricing | 2026-10-27; free-tier note 2026-10-28 |
| RDS PostgreSQL db.t4g.micro, Single-AZ | per hour | ≈ $0.016/h (≈ $11.70/mo) + storage | Legacy plan: 750 h, 20 GB storage and 20 GB backup per month for 12 months (verified 2026-10-27); new plan: credits only | **Yes** | Third-party calculators for the price (AWS tables did not load); aws.amazon.com/rds/postgresql/pricing for the free tier | Price **unverified** |
| Application Load Balancer | per hour + per LCU | Not researched | Not researched | **Yes** | n/a | **Unverified** |

### Only if measurements require them (not in the pilot)

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Lambda SnapStart: cache | per GB-second while the version is active | $0.0000015046 (≈ $3.90/mo at 1 GB) | None stated | **Yes**, while active | aws.amazon.com/lambda/pricing | 2026-10-28. The rate is shown as an example and is not labelled .NET- or arm64-specific. **Partly unverified.** |
| Lambda SnapStart: restore | per GB restored | $0.0001397998 | None stated | No | same | 2026-10-28 (same caveat) |
| EventBridge Scheduler warm-up ping | per invocation | Roughly free at one ping every few minutes | About 14M invocations/month free (from memory) | No | aws.amazon.com/eventbridge/pricing | **Unverified** |

### Alternatives considered (not used)

| Item | Pricing unit | Ongoing price | Free tier / credits | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Secrets Manager (instead of Parameter Store) | per secret per month + per 10,000 API calls | $0.40/secret/month + $0.05/10,000 calls | Plan credits only | **Yes** | aws.amazon.com/secrets-manager/pricing (pricing examples) | 2026-10-28 |

## External services

### Vapi

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Platform (hosting) fee | per call minute | $0.05/min | $5 credit for new accounts | No | vapi.ai/pricing | 2026-10-27 |
| Provider costs (STT, LLM, TTS) | per minute (provider-dependent) | Passed through without markup; depends on the chosen models. **Measured: ≈ $0.063/min in total** including the platform fee (below). The deck estimated ≈ $0.09/min. | Included in the $5 credit | No | vapi.ai/pricing; Vapi end-of-call reports | Pass-through model verified 2026-10-27; total measured 2026-11-06 (test assistant). Billed cost with the real assistant: task 10.2. |
| Telephony on the Vapi-managed number | per minute | $0 | n/a | No | vapi.ai/pricing | 2026-10-27 |
| Phone number | per number per month | 1 number included in the base plan; extra lines $10/line/month | The first number is free and needs no payment method (US area codes, inbound only) | Extra lines: **Yes** | docs.vapi.ai/phone-calling; vapi.ai/pricing | 2026-10-27 |
| Concurrent calls | per plan | 4 included in the base plan | n/a | n/a | vapi.ai/pricing | 2026-10-27 |

#### Measured cost per minute (task 10.3)

From the `cost` and `costBreakdown` fields of Vapi's end-of-call reports for the six capture-mode test calls of
2026-10-30 (raw captures, git-ignored). Model `gpt-4o-mini` (OpenAI), Vapi's default transcriber (Deepgram
`nova-2-phonecall`) and voice (`vapi-v2`), recording off.

| Calls | Minutes | Cost | Per minute | Of which (83-second call) |
|---|---|---|---|---|
| 6 (19 s to 115 s) | 5.27 | $0.3343 | **$0.063** (range $0.060–0.071) | Vapi platform $0.069 ($0.05/min), transcriber $0.014, voice $0.002, model $0.0002, call analysis $0.0013 |

**Caveats:**
- **The test assistant was small:** a short prompt, and a tool call on only 2 of the 6 calls. The real assistant sends a
  prompt of about 1,000 tokens and makes one tool round trip per caller turn (two model calls), so its model cost is
  higher. At `gpt-4o-mini` prices that is still a fraction of a cent per minute, but it is **unverified** until task
  10.2's calls.
- **These are Vapi's reported costs, not an invoice.** Task 10.2 records the billed cost per minute from the Vapi
  dashboard.
- **Call analysis (summary) was charged by default** ($0.0013 per call). Our backend does not use it. Turning it off is a
  small saving, to look at with the 10.2 data.

### Google Calendar (change `google-calendar-booking`)

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Calendar API requests | per request | $0 for standard use, up to 1,000,000 requests per day per project; charges for exceeding quota limits are "planned … later in 2026" | n/a | No | developers.google.com, Calendar API "Manage quotas" | 2026-11-08 |
| Expected use | per call | One request per availability check, two per booking (free/busy and insert), one token refresh per instance per hour: a few thousand requests a month at the pilot volume | | No | design C8 | estimate |
| Google Cloud project and OAuth client | per project | $0 (no billing account needed for the Calendar API) | | No | from memory | **Unverified** |
| Token encryption keys (Stage 2) | | Decided in `deploy-aws-pilot` (a KMS customer key would be a fixed monthly cost) | | Possibly | design C6 | **Unverified** |

### Speech recognition (change `smoother-call-turns`)

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Deepgram Nova-3 through Vapi (replaces Vapi's default transcriber) | per call minute | Passed through by Vapi; whether it differs from the default ($0.014 for an 83-second call on 2026-11-06) is **unverified** | Vapi credit | No | vapi.ai/pricing (pass-through) | **Unverified**: read from the first call's cost breakdown (task 4.3) |

### Alert emails (change `urgent-lead-notifications`)

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Stage 1: folder sender | n/a | $0: emails are written to a local folder, nothing is sent | n/a | No | design N1 | n/a |
| Amazon SES outbound email (Stage 2) | per 1,000 emails | $0.10 on the default (à la carte) plan; fixed-fee plans and dedicated IPs not used | Not relied on | No | aws.amazon.com/ses/pricing | 2026-11-09 |
| SES sandbox | per region | $0; only to verified recipients, 200 messages per 24 h, 1 per second, until production access is granted | n/a | No | SES docs, "Request production access" | 2026-11-09 |
| Expected use | per month | One email per safety escalation or urgent request: a few hundred at the pilot volume, so a few cents | | No | estimate | estimate |

### Transfers to a person (change `live-transfer`)

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Transferred call leg | per minute | Billed by Vapi for the outbound leg; amount **unverified** until the real-call test (task 4.2) | Vapi credit | No | vapi.ai/pricing | **Unverified** |
| Imported number, if the free Vapi number cannot transfer | per number per month | Owner decision (for example the manager's Twilio account) | | **Yes** | design X6 | **Unverified** |

### Confirmation texts (change `caller-confirmations`)

| Item | Pricing unit | Ongoing price | Free tier / credits (separate) | Fixed? | Source | Verified |
|---|---|---|---|---|---|---|
| Stage 1: folder sender | n/a | $0: texts are written to a local folder, nothing is sent | n/a | No | design T2 | n/a |
| Twilio SMS, US long code | per outbound segment | $0.0083 | Trial credit only | No | twilio.com/en-us/sms/pricing/us | 2026-11-09 |
| US carrier fees | per outbound segment | $0.0035 (AT&T) to $0.005 (Verizon, US Cellular) | n/a | No | same | 2026-11-09 |
| Twilio local number | per number per month | $1.15 | n/a | **Yes** | same | 2026-11-09 |
| A2P 10DLC brand and campaign registration | one-off and monthly | Amounts on Twilio's 10DLC page | n/a | **Yes** (campaign fee) | same ("subject to registration onboarding fees") | **Unverified** |
| Expected use | per text | At most two segments: about $0.025 at the dearest carrier; a few dollars a month at the pilot volume if most callers agree | | No | design T4 | estimate |

### Others

Twilio is used for texts only (`caller-confirmations`); voice stays on Vapi (owner decision 2026-10-30). Other
telephony and messaging providers are compared in a later change if customer-owned numbers are needed.

## Pilot estimate

Assumes about 1,500 calls/month, ≈ 3 minutes each, ≈ 10 reads and ≈ 15 writes per call (transactions count double),
and **no free tier**.

| Item | Estimate per month |
|---|---|
| DynamoDB requests (≈ 15k RRU + 45k WRU) | ≈ $0.03 |
| DynamoDB storage and PITR (MBs) | < $0.01 |
| Lambda (≈ 30k invocations, short duration) | < $1 |
| API Gateway HTTP API (≈ 30k requests) | ≈ $0.03 |
| Cognito Lite (a handful of users) | $0 (always-free 10,000 MAUs) |
| CloudFront Free plan + S3 | ≈ $0–1 |
| CloudWatch logs and 3 alarms | ≈ $0–1 |
| **AWS total** | **≈ $0–3** |
| **Vapi** (1,500 × 3 min × ≈ $0.063 measured; ≈ $0.09 deck estimate) | **≈ $285–405**, variable, per customer usage |

**Fixed monthly cost at zero traffic:** ≈ $0 on AWS (at most ≈ $0.30 for alarms beyond the free 10), plus $0 for
Vapi's first number. Vapi minutes dominate, and they scale with customer usage, which subscription pricing covers.

## Before Stage 2

1. Check the account plan in **Billing → Free Tier** (see above).
2. Re-check every **unverified** row, especially the Lambda arm64 rate, the CloudWatch rates and KMS.
3. Confirm the measured Vapi ≈ $0.063/min with the billed cost per minute of the real assistant (task 10.2).
