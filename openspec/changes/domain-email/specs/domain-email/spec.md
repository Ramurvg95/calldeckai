# Spec Delta

## Purpose

Email from the platform is sent from the company's own verified domain, so it is trusted by inboxes and accepted for
SES production access.

## ADDED Requirements

### Requirement: The domain is verified with DKIM
With a configured domain, the website stack SHALL create an SES identity for the domain with DKIM signing and SHALL
create its DKIM records in the domain's Route 53 zone.

#### Scenario: Domain identity
- **WHEN** the website stack is deployed with the domain calldeckai.com
- **THEN** SES has a calldeckai.com identity and Route 53 has its three DKIM CNAME records

### Requirement: Sending from the domain
When the sender is on a verified domain, the pilot SHALL NOT create an address identity, and the function SHALL be
allowed to send only from the configured sender address.

#### Scenario: Sender on the domain
- **WHEN** the pilot is deployed with sender notifications@<domain> and senderOnVerifiedDomain
- **THEN** there is no address identity in the pilot, and the send permission's From condition is that address
