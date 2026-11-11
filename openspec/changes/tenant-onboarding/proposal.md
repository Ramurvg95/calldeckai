# Proposal: Business onboarding by invitation

## Why

Today a business exists only when a developer runs `seed`, and people sign in only with developer tokens pasted into
the sign-in page. To take real customers, the platform owner must be able to:
- set a business up;
- send its owner a link to join;
- know that the owner sees **only their own business**.

The owner chose this as the next step (2026-11-10), before restaurants, because every paying customer needs it.

Data isolation is already in place: every dashboard request is bound to one business from the signed-in person's
membership, never from the request. What is missing:
- a way to create businesses and memberships without the seed file;
- an invitation that turns "a person who signed in" into "a member of that one business";
- roles inside a business.

## What Changes

- **Platform admin area** (`/admin`, only for platform admins). The platform owner can:
  - list businesses;
  - create a business (id, name, time zone, trades);
  - edit its settings with the existing Settings page;
  - assign its phone number;
  - invite its owner, and see whether the invitation was accepted.

  Platform admins are granted only by a developer command (`grant-admin`), never from the web. Every admin action is
  logged with who did it and to which business.
- **Invitations.**
  - An invitation is a one-time link (`/join?code=…`) emailed to one address, for one business and one role.
  - It works once and expires after 7 days.
  - It can be revoked, and re-sending it replaces the old link.
  - Only a hash of the code is stored, and the code is never logged.
  - When the login service provides a verified email, the link works only for the invited address.
- **Joining.** The invited person signs in (or creates a login), then accepts. They become a member of that business
  only, and land on its dashboard.
- **Roles in a business:**
  - **Owner:** everything, including settings, calendar and team.
  - **Staff:** calls, overview and calendar view; settings read-only.

  Existing memberships, including the seeded `demo-owner`, become owners.
- **Team page** (`/team`, owners only): who is a member, pending invitations, invite staff, remove a member (and the
  owner cannot remove themselves as the last owner).
- **Login service stays switchable.** The API already accepts standard JWTs, so any OpenID Connect provider (Cognito
  or a third party) plugs in by configuration. Locally, development tokens keep working. A dev sign-in creates a
  token for any name, so the join flow can be tried end to end without AWS. The production sign-in button is a later
  change, once the provider is chosen.

## Capabilities

### New Capabilities

- `tenant-onboarding`: platform admins, creating businesses, invitations and joining.
- `business-team`: roles inside a business and the owner's Team page.

### Modified Capabilities

None in `openspec/specs/` yet. The `tenancy` and `business-settings` behaviour in unarchived changes gains roles here:
settings saves and calendar changes need the owner role. **Archive after `mvp-first-call-journey` and
`business-settings`.**

## Out of scope

- **Choosing and connecting the production login service**, including its sign-in page. It is behind configuration,
  and is a separate change (needs AWS or vendor approval).
- **Self-service sign-up** (a business creating itself). Businesses are created only by a platform admin.
- **Billing.**
- **More than two roles.**
- **Restaurants** (the next change).
- **Sending the invite email through SES in AWS.** Locally it is written to `outbox/` like the alert emails.

## Impact

- **Code:**
  - platform items for businesses, invitations and admins;
  - a reverse membership item, so a business can list its members;
  - admin and invitation endpoints;
  - role checks on the settings and calendar endpoints;
  - web pages `/admin`, `/join` and `/team`;
  - the sign-in page in development.
- **Commands:** `grant-admin <user>` and `revoke-admin <user>`. `seed` also registers the business.
- **Tests:**
  - tenant isolation for every new endpoint;
  - admin-only access;
  - invite single use, expiry, revoke and email match;
  - roles;
  - log lines contain no codes and no email addresses;
  - Vitest tests for each page;
  - break proofs.
- **Cost:** none locally. Invite emails will use SES at the alert-email rate once deployed.
