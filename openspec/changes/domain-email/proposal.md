# Proposal

## Why

AWS SES is in its sandbox: email reaches only verified addresses (one, the Gmail sender), so kitchen alerts and
invitations to a restaurant's own inbox fail. Leaving the sandbox needs a production-access request, which AWS
approves more readily, and inboxes trust more, when mail comes from a verified business domain rather than a Gmail
address. The company now has calldeckai.com, with its DNS in Route 53 (company-website).

## What Changes

- The website stack verifies **calldeckai.com** as an SES identity with Easy DKIM; the three DKIM records are created
  in its Route 53 zone.
- The pilot can send from an address on that verified domain (`notifications@<domain>`) without creating an
  address identity of its own (`-c senderOnVerifiedDomain=true`); the function may still send only from the one
  configured address.
- Docs: the switch, and the text for SES production access.

## Capabilities

### New Capabilities
- `domain-email`: email sent from the company domain, verified with DKIM.

### Modified Capabilities

## Impact

`SiteStack`, `PilotStack`, `Program.cs`, infra tests, docs. AWS (owner-approved): an SES domain identity and three
DNS records; the pilot's sender parameter changes and its Gmail identity is removed. Production access is an owner
request in the console.

## Out of scope

- A custom MAIL FROM domain, bounce and complaint processing beyond SES's own suppression list.
