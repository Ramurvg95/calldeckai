# Tasks

## 1. Build

- [x] 1.1 Domain identity with Easy DKIM in `SiteStack`; `senderOnVerifiedDomain` in `PilotStack`. Verify: infra
  tests for both stacks; break proofs; `cdk diff` of both.
  Done: 2 new infra tests (domain identity with 3 DKIM records; no address identity with the From condition kept),
  2 updated; 80 infra tests. Break proofs 2/2. `cdk diff`: website +identity +3 DKIM records; pilot -Gmail identity,
  function code from the rebuild.
- [x] 1.2 Docs: the switch order and the production-access request text. Verify: read through.
  Done: docs/aws-pilot.md "Email from the company domain", with the switch order and the request text.

## 2. AWS (owner-approved)

- [x] 2.1 Deploy the website stack; wait until SES shows calldeckai.com verified. Then deploy the pilot with
  `SenderEmail=notifications@<domain>` and `-c senderOnVerifiedDomain=true`. Verify: a kitchen email arrives
  from notifications@<domain> with DKIM pass (message headers).
  Progress 2026-11-30: website stack deployed (owner-approved, 167 s); calldeckai.com VerifiedForSending true, DKIM
  SUCCESS 30 s later; the 3 DKIM CNAMEs resolve publicly; the Hostinger MX records unchanged. Remaining: the pilot.
- [x] 2.2 **Owner:** request SES production access. Verify: the account shows production access.
  Progress 2026-12-01: submitted by CLI on the owner's request (`sesv2 put-account-details`, transactional, website
  https://calldeckai.com, the use case in the docs); review PENDING. Account suppression on for BOUNCE and COMPLAINT.
  Done 2026-12-02: SES production access granted (case by email; account production true, 50,000 a day, 14 a
  second). Pilot deployed with the domain sender (owner-approved, 170 s): the function's sender is notifications@<domain>,
  only the domain identity remains, /health 200. A test from that address to the support mailbox was accepted by SES.
  Open: the owner confirms it arrived with dkim=pass, and one app email (an invitation or an order).
