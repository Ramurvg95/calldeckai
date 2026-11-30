# Proposal

## Why

Carriers approve business texting (10DLC brand and campaign, or toll-free verification) only for a company with a live
website on its own domain that shows the legal name and contact details, a privacy policy with an SMS section, and SMS
terms. The company has no website. The owner's manager wants it hosted in the pilot AWS account with everything else,
not on a separate web host. The domain is still being chosen, so the site must be ready to go live on the domain
later, without rework.

## What Changes

- A static company website (Home, Privacy Policy, SMS Terms, Contact) built from templates and one details file; the
  build refuses incomplete details or an email that is not on the site's domain. (Written before this change, in
  `website/`.)
- A new, separate AWS stack for the website in us-east-2: a private bucket read only by CloudFront, https, short
  addresses (`/privacy`, `/sms-terms`), and a not-found page.
- Optional custom domain on the same stack: when a domain and its certificate are given, the site answers on the
  domain and `www`, with `www` sent to the plain domain, and the DNS records are managed in Route 53.
- The deploy refuses to publish the example details (fake address and email) unless the owner asks for a preview.
- Docs: how to build, preview and deploy the website, and how to add the domain.

## Capabilities

### New Capabilities
- `company-website`: the public company website carriers review: required pages and content, hosting, addresses and
  the custom domain.

### Modified Capabilities

## Impact

- New: `infra/DispatchAi.Infra/SiteStack.cs`, its tests, `website/` (pages, build script, README).
- `infra/DispatchAi.Infra/Program.cs` defines a second stack, so deploy commands name the stack
  (`cdk deploy DispatchAiPilot`); docs updated.
- AWS (only with owner approval): one bucket, one CloudFront distribution, later one Route 53 hosted zone ($0.50 a
  month) and a free certificate.

## Out of scope

- Moving the dashboard to `app.<domain>` (needs the domain; a later change, with the sign-in addresses).
- Business email (Hostinger mailbox) and its DNS records beyond what the domain step documents.
- A contact form, analytics, cookies or any script on the website.
- The 10DLC or toll-free applications themselves.
