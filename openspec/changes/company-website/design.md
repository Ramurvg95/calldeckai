# Design

## Context

The pilot runs as one CDK stack, `DispatchAiPilot`, in us-east-2 (the organization's policy blocks us-east-1 for
CloudFormation and most services). The dashboard is already a private S3 bucket behind CloudFront with Origin Access
Control. The website pages and their build (`website/`) exist; this change hosts them. The domain is not chosen yet.

## Goals / Non-Goals

**Goals:** host the website now on a CloudFront address for review, and make adding the domain a configuration step,
not new code.

**Non-Goals:** the dashboard on `app.<domain>`, email hosting, anything dynamic on the website.

## Decisions

**D1. A separate stack, `DispatchAiSite`.** The website has nothing in common with the pilot's data, API or sign-in.
A separate stack deploys and rolls back on its own, cannot touch the pilot by mistake, and keeps the pilot's tests
(which expect one bucket and one distribution) unchanged. Alternative: add it to `DispatchAiPilot`, rejected: every
website edit would redeploy the pilot. Cost of the choice: deploy commands must name the stack.

**D2. The same private-bucket pattern as the dashboard.** Block all public access, S3-managed encryption, TLS only,
read by CloudFront through Origin Access Control; https redirect; AWS's managed security-headers policy; the managed
optimized cache policy, with the whole site invalidated on each deploy. No S3 website hosting (it would need a public
bucket).

**D3. One viewer-request CloudFront function** for two jobs: `www.` hosts are redirected (301) to the plain domain
with the same path and query, and a path without a dot gets `.html` (`/privacy` → `/privacy.html`). `/` is left to
the default root object.

**D4. Not found.** With Origin Access Control and no list permission, S3 answers a missing file with 403. Both 403 and
404 are mapped to `/404.html` with status 404. This is safe here because the website has no API behind it (the
dashboard avoids this for its `/api/*`).

**D5. The certificate is made once with the AWS CLI in us-east-1 and passed in by ARN.** CloudFront accepts
certificates only from us-east-1, and the organization's policy blocks CloudFormation there, so a us-east-1 stack is
not possible. Alternatives: CDK's `DnsValidatedCertificate` (deprecated, adds a Lambda), rejected; Hostinger DNS with
CNAME records only, rejected: the plain domain cannot be a CNAME. Whether ACM itself is allowed in us-east-1 is checked
read-only before relying on it (task 1.3); if not, the manager must allow ACM there.

**D6. Route 53 hosts the DNS when a domain is configured.** The stack creates the hosted zone (kept on removal: its
name servers are set at the registrar) with alias records for the domain and `www` (IPv4 and IPv6), and outputs the
name servers. Mail records for the domain's email are added in the domain step.

**D7. Example details are not deployed by accident.** The build writes `dist/site-build.json` (brand, domain, and
whether the example details were used); it is not uploaded. `Program.cs` adds `DispatchAiSite` only when that file
exists and either the real details were used or the owner passes `-c sitePreview=true`.

## Risks / Trade-offs

- [ACM blocked in us-east-1] → read-only check first; the manager's policy change is the fallback.
- [Name servers changed at Hostinger take hours] → done before the 10DLC submission, checked with `dig`.
- [A preview on a CloudFront address with example details is public] → only with `sitePreview=true`, and the pages
  hold no real personal data.

## Migration Plan

Deploy: `npx --no-install cdk deploy DispatchAiSite --profile dispatch-pilot` (owner-approved). Rollback:
`cdk destroy DispatchAiSite` removes the bucket and distribution; the hosted zone stays.
