# Tasks

## 1. Website stack (no domain needed)

- [x] 1.1 `SiteStack`: private bucket, Origin Access Control, CloudFront with https, security headers, the
  viewer-request function (short paths, `www` redirect), 404 mapping, the upload with invalidation; optional domain
  (hosted zone, aliases, records, name-server output) when `siteDomain` and `siteCertificateArn` are both given;
  `Program.cs` adds it only per D7; the website build writes `site-build.json` and a `404.html`. Verify: infra tests
  for each spec requirement (the function tested by running its code), break proofs, `cdk synth` of both stacks.
  Done: 46 new tests (61 infra tests in all, run in series: the CDK's jsii runtime breaks when two test classes
  synthesize at once), 0 warnings. Break proofs 14/14 caught (public bucket, http allowed, short paths, 302, query
  dropped, 403 unmapped, build record uploaded, zone deleted, any-region certificate, example deployable, Gmail
  allowed, privacy sentence removed, 404 base removed, footer link removed). `cdk ls`: example build gives only
  DispatchAiPilot with the reason printed; `-c sitePreview=true` gives both; synth with a test domain gives the zone,
  4 records, outputs SiteUrl and NameServers; `siteDomain=www.example.com` is refused.
- [x] 1.2 Docs: `website/README.md` and `docs/aws-pilot.md` (stack names in deploy commands, preview, domain steps).
  Verify: the documented commands run (`synth`, the build).
  Done: `docs/aws-pilot.md` (stack names in every deploy and destroy, a Company website section), `website/README.md`;
  `cdk ls`, `cdk synth DispatchAiSite` and `node website/build.mjs` run as documented.
- [x] 1.3 Read-only check that ACM can be used in us-east-1 (`aws acm list-certificates --region us-east-1`). Verify:
  the command's real result recorded here.
  Done 2026-11-30: `acm list-certificates --region us-east-1` returned 0 certificates (no deny);
  `iam simulate-principal-policy` for the deploy role with aws:RequestedRegion=us-east-1: `acm:RequestCertificate`
  allowed, `route53:CreateHostedZone` allowed, both AllowedByOrganizations=True. D5 holds: no policy change needed.

## 2. Preview (owner-approved AWS)

- [x] 2.1 **AWS (owner-approved):** deploy `DispatchAiSite` with `sitePreview=true`. Verify: every page over https,
  `/privacy` short address, http → https, a missing page gives 404, the bucket refuses direct access.
  Done differently: no preview was needed; the site went straight to the domain (3.1), where every one of these
  checks ran on the live site.

## 3. Domain (when bought)

- [x] 3.1 **Owner:** domain and mailbox at Hostinger. **AWS (owner-approved):** the certificate in us-east-1 (DNS
  validation), the real details, deploy with the domain, the name servers set at Hostinger, mail records. Verify:
  `https://<domain>` and the `www` redirect, the certificate, email to and from the mailbox.
  Progress 2026-11-30: domain calldeckai.com registered (Hostinger); mailbox support@ created, tested both ways by the
  owner; certificate for calldeckai.com and www requested in us-east-1 (owner-approved), validated through Hostinger
  DNS, ISSUED. The mail and validation records are carried into Route 53 from `website/dns.json` (`SiteDns`, checked
  on load; 12 new tests, 73 infra tests in all; break proofs 6/6). `cdk diff DispatchAiSite` with the domain: bucket,
  distribution, zone, 4 website records, MX, 2 TXT, 7 CNAMEs; the pilot unchanged.
  Deployed 2026-11-30 (owner-approved, 302 s), with the manager's wording (setup in minutes, AI-native automotive CRM).
  Checked through the CloudFront address: `/`, `/privacy`, `/sms-terms`, `/contact`, `/styles.css` 200; unknown paths
  and `site-build.json` 404; http 301 to https; the bucket directly 403; the privacy sentence and real details served.
  With Host calldeckai.com: 200, certificate valid (CN calldeckai.com, SAN www, until 2027-06-16); www 301 to
  https://calldeckai.com/privacy?x=1. `route53 test-dns-answer` against public DNS: MX, SPF, DMARC, 3 DKIM,
  autodiscover, autoconfig, both validation CNAMEs identical (TXT differs only by display quoting). Remaining: name
  servers at Hostinger, then the checks on the live domain and email both ways.
  Done 2026-11-30: after the name servers moved, the owner sent and received mail at support@ both ways.
