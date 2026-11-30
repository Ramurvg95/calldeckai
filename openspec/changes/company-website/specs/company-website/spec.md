# Spec Delta

## Purpose

The public company website that phone carriers review before approving business texting: its pages, its required
content, and how it is served.

## ADDED Requirements

### Requirement: Pages carriers review
The website SHALL have a home page, a Privacy Policy, SMS Terms and a Contact page. Every page SHALL show the legal
company name, address, phone and email, and SHALL link to the Privacy Policy and the SMS Terms.

#### Scenario: A reviewer opens any page
- **WHEN** a reviewer opens any page of the website
- **THEN** the page shows the legal name, address, phone and email, and links to the Privacy Policy and SMS Terms

### Requirement: Required texting content
The Privacy Policy SHALL state that mobile information and texting opt-in data are not shared with third parties for
marketing. The SMS Terms SHALL state the program, how callers agree (by voice on the call), message frequency, that
message and data rates may apply, STOP and HELP, that carriers are not liable for delayed messages, and sample
messages.

#### Scenario: A reviewer checks the SMS Terms
- **WHEN** a reviewer reads the SMS Terms
- **THEN** each item above is present, with a link to the Privacy Policy

### Requirement: Details are complete and consistent
The website SHALL NOT be built with a missing detail, a phone number not in +1 format, or an email that is not on the
website's own domain.

#### Scenario: Gmail address
- **WHEN** the details give an email on another domain
- **THEN** the build fails and names the problem

### Requirement: Example details are never published by accident
The deploy SHALL NOT publish a website built from the example details unless the owner explicitly asks for a preview.

#### Scenario: Deploy without real details
- **WHEN** the website was built from the example details and no preview was asked for
- **THEN** the website is not part of the deploy

### Requirement: Served securely
The website SHALL be served only over https, from storage that is not publicly readable except through the website's
own address.

#### Scenario: Plain http
- **WHEN** someone opens the website over http
- **THEN** they are redirected to https

#### Scenario: Direct storage access
- **WHEN** someone requests a file from the storage directly
- **THEN** access is denied

### Requirement: Short addresses and unknown pages
The website SHALL serve `/privacy`, `/sms-terms` and `/contact` as the matching pages, and SHALL answer an unknown
address with a not-found page and status 404.

#### Scenario: Short address
- **WHEN** someone opens `/sms-terms`
- **THEN** the SMS Terms page is shown

#### Scenario: Unknown page
- **WHEN** someone opens an address that does not exist
- **THEN** a not-found page with a link home is shown, with status 404

### Requirement: Custom domain
When a domain and its certificate are configured, the website SHALL answer on the domain and on `www.<domain>`, and
`www` SHALL redirect permanently to the plain domain, keeping the path.

#### Scenario: www address
- **WHEN** someone opens `https://www.<domain>/privacy`
- **THEN** they are redirected permanently to `https://<domain>/privacy`
