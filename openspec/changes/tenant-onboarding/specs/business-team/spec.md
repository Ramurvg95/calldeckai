# Spec Delta

## Purpose

Roles inside a business, and how its owners manage who can see it.

## ADDED Requirements

### Requirement: Members have a role
Each membership SHALL have the role owner or staff. Memberships made before roles existed SHALL be owners. The
dashboard SHALL know the signed-in member's role.

#### Scenario: Existing member
- **GIVEN** the demo membership seeded before this change
- **WHEN** `demo-owner` signs in
- **THEN** they are an owner

### Requirement: Only owners change settings, the calendar and the team
Saving settings, connecting, choosing or disconnecting the calendar, and inviting or removing members SHALL require the
owner role; staff SHALL get 403. Staff SHALL see calls, the overview, the calendar connection and the settings
(read-only).

#### Scenario: Staff cannot save settings
- **WHEN** a staff member saves the settings
- **THEN** the response is 403 and nothing is stored, and the page showed the settings without a save action

### Requirement: Owners manage the team
The Team page SHALL list the business's members (name or email, role, joined date) and pending invitations, and let an
owner invite staff or owners, revoke a pending invitation, and remove a member. The last owner SHALL NOT be removable.
A removed member SHALL lose access on their next request.

#### Scenario: Staff invited
- **WHEN** the owner invites tech@rapid.example as staff
- **THEN** the invitation is listed as pending and an email is sent

#### Scenario: Member removed
- **WHEN** the owner removes a staff member
- **THEN** that member's next dashboard request is refused with 403

#### Scenario: Last owner kept
- **WHEN** the only owner tries to remove themselves
- **THEN** it is refused, saying a business needs at least one owner

#### Scenario: Members of another business are never listed
- **WHEN** an owner of `rapid-plumbing` opens the Team page
- **THEN** only `rapid-plumbing`'s members and invitations are listed
