# Spec Delta

## Purpose

How a business is set up by the platform owner and how its people join it by invitation, so that each person sees only
the businesses they were invited to.

## ADDED Requirements

### Requirement: Only platform admins can use the admin area
The admin API (`/api/admin/*`) and the admin pages SHALL be available only to users granted platform admin by the
`grant-admin` command. Being a member or owner of a business SHALL NOT make a user a platform admin, and no web request
SHALL be able to grant it.

#### Scenario: A business owner is refused
- **WHEN** a user who is an owner of a business but not a platform admin calls any `/api/admin` endpoint
- **THEN** the response is 403 and nothing is read or changed

#### Scenario: Admin granted from the command line
- **WHEN** a developer runs `grant-admin platform-owner`
- **THEN** `platform-owner` can use the admin area, and the command's output names the user

### Requirement: A platform admin creates a business
A platform admin SHALL create a business with an id, a name, a time zone and at least one trade. The business's
settings SHALL be validated as for seeding. Creating a business with an id that exists SHALL be refused.

#### Scenario: Business created
- **WHEN** the admin creates `rapid-plumbing` named "Rapid Plumbing" in America/Chicago with plumbing
- **THEN** it is listed in the admin area with no members and no phone number, and its settings can be edited

#### Scenario: Id taken
- **WHEN** the admin creates a business with an id that exists
- **THEN** the response is 409 and the existing business is unchanged

### Requirement: Admin actions are audited
Every admin action SHALL be logged with the admin's user id, the action and the business id, never invitation codes or
email addresses. When an admin edits a business's settings, the settings' "last saved" SHALL show the change as made by
the platform.

#### Scenario: Audit line
- **WHEN** the admin invites the owner of `rapid-plumbing`
- **THEN** a log line names the admin, "invite created", `rapid-plumbing` and the role, and contains neither the
  address nor the code

### Requirement: An invitation is a one-time, expiring link for one business and role
An invitation SHALL be for one email address, one business and one role. Its link SHALL carry a random code of at least
128 bits, of which only a hash is stored. It SHALL be usable once, SHALL expire 7 days after it was sent, and SHALL be
revocable. Sending it again SHALL replace the previous link. Its email SHALL be sent through the alert email sender.

#### Scenario: Invitation sent
- **WHEN** the admin invites owner@rapid.example as owner of `rapid-plumbing`
- **THEN** an email to that address contains a join link, and the admin area shows the invitation as pending with its
  expiry date

#### Scenario: Expired link
- **GIVEN** an invitation sent 8 days ago
- **WHEN** someone opens its link and accepts
- **THEN** they are told the invitation has expired and to ask for a new one, and no membership is created

#### Scenario: Resent invitation
- **WHEN** the admin re-sends an invitation
- **THEN** the old link no longer works and the new one does

### Requirement: Accepting an invitation makes the user a member of that business only
A signed-in user who accepts a valid invitation SHALL become an active member of exactly that business with exactly
the invited role, and SHALL then see only the businesses they are a member of. When the user's token carries a
verified email, it SHALL match the invited address. Any failure SHALL give the same message whether the code is unknown,
used, revoked or expired, so codes cannot be probed; acceptance attempts SHALL be rate limited.

#### Scenario: Owner joins
- **GIVEN** a pending owner invitation for `rapid-plumbing`
- **WHEN** a signed-in user with no memberships accepts it
- **THEN** they are an owner of `rapid-plumbing`, land on its overview, and cannot see any other business's calls,
  settings or members

#### Scenario: Used link
- **WHEN** a second user opens an invitation that was already accepted
- **THEN** they are told the link is not valid, and are not a member

#### Scenario: Wrong account
- **GIVEN** an invitation for owner@rapid.example
- **WHEN** a user whose verified email is someone@else.example accepts it
- **THEN** it is refused, says to sign in with the invited address, and stays pending

### Requirement: Seeded businesses are registered
`seed` SHALL register the business in the admin list as well as creating its data, so seeded and admin-created
businesses look the same.

#### Scenario: Demo business listed
- **WHEN** a developer seeds the demo tenant
- **THEN** the admin area lists "Main Street Home Services" with its member and phone number
