# Cost assumptions

What each stage of DispatchAI is expected to cost, and where every number comes from. Required by the
`platform-operations` spec. **Re-verify every AWS price before the `deploy-aws-pilot` change is approved.**

## How to read this page

Each AWS line item has these columns:

- **Ongoing price**: what you pay once any free allowance or credit is used up.
- **Free tier / credits**: kept separate from the ongoing price, because eligibility depends on your account.
- **Fixed?**: *fixed* is charged every month even with zero traffic; *usage* is charged only when used.
- **Status and date**:
  - *Verified* means checked against the official AWS or Vapi page on that date.
  - *Verified (example)* means the figure appears only in a worked example on the official page, because the rate
    table didn't render.
  - *Third-party* comes from a non-AWS source.
  - *Unverified* means remembered or estimated: do not rely on it.

All AWS prices are for **US East (N. Virginia)** and exclude tax.

## Your AWS account's eligibility: check it, don't assume

AWS currently describes two kinds of account (verified 2026-10-27,
[aws.amazon.com/free](https://aws.amazon.com/free/)):

- **Free plan.** New accounts get "$100 in credits immediately", plus up to $100 more for exploring services. The
  account closes "6 months after you open it or when your credits run out, whichever comes first". Only selected
  services are available, and nothing is billed unless you upgrade.
- **Paid plan.** All services, billed by usage. New Paid-plan customers can also get up to $200 in credits.

Some service pages still describe the older **12-month free tier**. For example, the RDS page says new accounts get
750 hours per month for one year. These statements conflict with the current Free-plan description.

**Before Stage 2, check Billing and Cost Management → Free Tier in the AWS console** to see which allowances apply to
your account. Several allowances below (Lambda, DynamoDB storage, Cognito, CloudWatch) are listed per month; where
AWS says whether an allowance is permanent, the table notes it.

## Stage 1: local development (current)

| Item | Cost | Notes |
|---|---|---|
| AWS | **$0** | No AWS account, credentials or resources are used ([local-development.md](local-development.md)) |
| WSL, .NET, Java, DynamoDB Local, Node | $0 | Free software |
| Vapi live test calls | **Usage** | See [External services](#external-services-not-aws). Example: 200 test calls × 3 min = 600 min ≈ $54 at the deck's estimate of about $0.09/min (unverified). New accounts get $5 of credit |

## Stage 2: AWS pilot (planned, needs separate approval)

The architecture is in [ADR 0011](adr/0011-staged-hosting-lambda.md).
It contains **no NAT gateway, load balancer, EC2 or ECS compute, provisioned concurrency or always-on database instance.**

| Service | Item | Ongoing price | Free tier / credits | Fixed? | Status and date |
|---|---|---|---|---|---|
| Lambda | Requests | $0.20 per 1M requests | 1M requests per month | usage | Verified 2026-10-27 |
| Lambda | Duration, arm64 (planned) | $0.0000133334 per GB-second | 400,000 GB-seconds per month (shared with x86) | usage | Verified (example), 2026-10-28 |
| Lambda | Duration, x86 (reference) | $0.0000166667 per GB-second | as above | usage | Verified 2026-10-27 |
| API Gateway | HTTP API requests | $1.00 per 1M (first 300M) | 1M per month for 12 months from sign-up | usage | Verified (example), 2026-10-27 |
| DynamoDB (on-demand) | Write request units | $0.625 per 1M (transactional writes use 2 per KB) | Request allowance tied to provisioned mode; not confirmed for on-demand | usage | Verified (example), 2026-10-27 |
| DynamoDB (on-demand) | Read request units | $0.125 per 1M (transactional reads use 2 per 4 KB) | as above | usage | Verified (example), 2026-10-27 |
| DynamoDB | Storage | $0.25 per GB-month beyond the free allowance | First 25 GB | usage | Verified (example), 2026-10-27 |
| DynamoDB | Point-in-time recovery | $0.20 per GB-month | none stated | usage | Verified (example), 2026-10-27 |
| DynamoDB | On-demand backup | $0.10 per GB-month | none stated | usage | Verified (example), 2026-10-27 |
| SSM Parameter Store | Standard parameter (holds the Vapi secret) | No charge for storage or standard-throughput API calls | n/a (free) | none | Verified 2026-10-28 |
| Cognito | User pool, Lite tier | $0.0055 per monthly active user beyond the free allowance (first 90,000) | 10,000 MAU per month; "does not automatically expire at the end of your 12-month AWS Free Tier term" | usage | Verified 2026-10-28 |
| CloudWatch | Log ingestion | $0.50 per GB | 5 GB per month (ingestion, archive storage and Logs Insights scans combined) | usage | Verified (example), 2026-10-28 |
| CloudWatch | Log storage | Not confirmed (rate table didn't render). Logs are kept 14 days | included in the 5 GB above | usage | Unverified |
| CloudWatch | Standard-resolution alarm | $0.10 per alarm per month | 10 alarms | **fixed** if more than 10 | Verified (example), 2026-10-28 |
| CloudFront | Dashboard delivery, flat-rate Free plan | $0 per month; no overage charges | Plan includes 1M requests, 100 GB transfer and 5 GB S3 storage per month | none | Verified 2026-10-28 |
| S3 | Dashboard static files | GET $0.0004 per 1,000; storage price not confirmed | Free-plan credits apply | usage | GET verified (example) 2026-10-28; storage unverified |
| Lambda SnapStart | **Optional**, only if cold starts need it | Cache $0.0000015046 per GB-second while the version is active (≈ $3.90/month at 1 GB); restore $0.0001397998 per GB | none stated | **fixed** while enabled | Verified (example), 2026-10-27 |

### Pilot estimate (worked example)

**Assumptions** (to be replaced by measurements):

- 3 pilot businesses × 500 calls per month = 1,500 calls, averaging 3 minutes.
- About 10 Lambda invocations per call (one `assistant-request`, about 8 tool calls, one `end-of-call-report`),
  plus about 2,000 dashboard requests: **≈ 17,000 invocations per month**.
- 1 GB memory and about 300 ms per invocation.
- Per call: about 10 DynamoDB reads and about 15 writes, doubled for transactions.
- About 2 KB of logs per invocation.

| Item | Calculation | Before free allowances | After free allowances |
|---|---|---|---|
| Lambda requests | 17,000 × $0.20/1M | $0.003 | $0 |
| Lambda duration (arm64) | 17,000 × 1 GB × 0.3 s = 5,100 GB-s × $0.0000133334 | $0.07 | $0 |
| API Gateway HTTP API | 17,000 × $1.00/1M | $0.02 | $0 within the first 12 months |
| DynamoDB reads | 15,000 RRU × $0.125/1M | $0.002 | $0.002 |
| DynamoDB writes | 45,000 WRU × $0.625/1M | $0.03 | $0.03 |
| DynamoDB storage and PITR | under 0.1 GB | $0.02 | about $0.02 |
| CloudWatch logs | 34 MB × $0.50/GB | $0.02 | $0 |
| CloudWatch alarms | 3 × $0.10 | $0.30 | $0 |
| Cognito, Parameter Store, CloudFront | free tiers or no charge | $0 | $0 |
| **Total AWS** | | **≈ $0.50 per month** | **≈ $0.05 per month** |

The design's earlier "about $0–3 per month" is therefore conservative. Even at ten times this volume, the AWS bill
stays a few dollars. **The real cost driver is Vapi** (next section).

## Alternatives not used (reference prices)

These are **not** part of Stage 2. They are listed so the cost of each rejected alternative is visible. None of
them may be added without a documented requirement.

| Item | Ongoing price | Free tier / credits | Fixed? | Status and date | Why not used |
|---|---|---|---|---|---|
| NAT gateway | $0.045 per hour (≈ $33/month) + $0.045 per GB processed | Free-plan credits only | **fixed** | Verified (US East Ohio example), 2026-10-27 | Lambda runs outside a VPC ([ADR 0007](adr/0007-database-dynamodb.md)) |
| Interface VPC endpoint | $0.01 per hour per AZ (≈ $7.30/month each) + $0.01 per GB | Free-plan credits only | **fixed** | Verified (example), 2026-10-27 | No VPC needed |
| Public IPv4 address | $0.005 per hour (≈ $3.65/month), in use or idle | Free-plan credits only | **fixed** | Verified 2026-10-27 | No ALB, EC2 or public database |
| RDS PostgreSQL db.t4g.micro, Single-AZ | ≈ $0.016 per hour (≈ $11.70/month) + storage | 750 hours/month for 12 months on legacy accounts (RDS page); credits on Free-plan accounts | **fixed** | Price third-party (Holori, Bytebase); free tier verified 2026-10-27 | DynamoDB chosen ([ADR 0007](adr/0007-database-dynamodb.md)) |
| ECS Fargate, 0.25 vCPU / 0.5 GB, with ALB | ≈ $35–45/month total | Free-plan credits only (unverified) | **fixed** | Third-party / unverified | Lambda chosen ([ADR 0011](adr/0011-staged-hosting-lambda.md)) |
| Lambda provisioned concurrency | $0.0000041667 per GB-second while configured | none stated | **fixed** | Verified (example), 2026-10-27 | Cold starts are measured first |
| Secrets Manager | $0.40 per secret per month + $0.05 per 10,000 API calls | Up to $200 Free Tier credits (new customers) | **fixed** | Verified (example), 2026-10-28 | Parameter Store standard is free and enough for one static secret |

## External services (not AWS)

| Service | Item | Price | Fixed? | Status and date |
|---|---|---|---|---|
| Vapi | Hosting | $0.05 per minute (base plan, no success package) | usage | Verified 2026-10-27 |
| Vapi | Speech-to-text, LLM, text-to-speech | Provider cost "with no markup" (depends on the providers chosen) | usage | Verified 2026-10-27 |
| Vapi | Telephony on Vapi numbers | Free | none | Verified 2026-10-27 |
| Vapi | Phone number | 1 free inbound-only US number (base plan) | none | Verified 2026-10-27 |
| Vapi | Concurrent calls | 4 included; extra lines $10 per line per month | **fixed** per extra line | Verified 2026-10-27 |
| Vapi | Starting credit | $5 for new accounts | — | Verified 2026-10-27 |
| Vapi | All-in cost per minute | ≈ $0.09 (startup deck) | usage | **Unverified**; measured from real bills in milestone M9 |
| Twilio and other carriers | Not used in the MVP | — | — | See [telephony.md](telephony.md) |
| Stripe | Not used in the MVP | — | — | A later change |

**Pilot example:** 1,500 calls × 3 minutes = 4,500 minutes.

- Vapi hosting alone is 4,500 × $0.05 = **$225** (verified rate).
- All-in at about $0.09/min is **≈ $405 per month** (unverified estimate).

That is roughly 800 times the AWS cost, and it scales with every customer minute, so subscription pricing must
cover it.

## Before approving Stage 2

- [ ] Check the account's Free Tier status in the AWS Billing console.
- [ ] Re-verify every AWS price above in the AWS Pricing Calculator, especially the items marked unverified or
      verified only from an example.
- [ ] Set an AWS Budget alert (for example $10 per month) before deploying anything.
- [ ] Include a teardown procedure in the `deploy-aws-pilot` change.
- [ ] Replace the Vapi per-minute estimate with real numbers from the M9 test calls.

## Sources

**AWS**

- AWS Free Tier: https://aws.amazon.com/free/
- Lambda pricing: https://aws.amazon.com/lambda/pricing/
- API Gateway pricing: https://aws.amazon.com/api-gateway/pricing/
- DynamoDB on-demand pricing: https://aws.amazon.com/dynamodb/pricing/on-demand/
- Systems Manager (Parameter Store) pricing: https://aws.amazon.com/systems-manager/pricing/
- Secrets Manager pricing: https://aws.amazon.com/secrets-manager/pricing/
- Cognito pricing: https://aws.amazon.com/cognito/pricing/
- CloudWatch pricing: https://aws.amazon.com/cloudwatch/pricing/
- CloudFront pricing: https://aws.amazon.com/cloudfront/pricing/
- S3 pricing: https://aws.amazon.com/s3/pricing/
- VPC pricing (NAT gateway, public IPv4): https://aws.amazon.com/vpc/pricing/
- PrivateLink pricing: https://aws.amazon.com/privatelink/pricing/
- RDS for PostgreSQL pricing: https://aws.amazon.com/rds/postgresql/pricing/

**Third-party**

- RDS db.t4g.micro: https://calculator.holori.com/aws/rds/db.t4g.micro and
  https://www.bytebase.com/dbcost/rds/instance/db.t4g.micro/
- Fargate: https://cloudburn.io/blog/aws-fargate-pricing

**Vapi**

- Vapi pricing: https://vapi.ai/pricing
- Vapi phone numbers: https://docs.vapi.ai/phone-calling.md
