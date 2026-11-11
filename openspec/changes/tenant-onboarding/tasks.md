# Tasks

Builds on `mvp-first-call-journey` and `business-settings`; **archive after both**. Each milestone leaves
`dotnet build` (0 warnings), `dotnet test`, `npm run lint`, `npm test` and `npm run build` green. No new dependency.
No AWS. Each behaviour's test is shown to fail with the code broken on purpose, then the code restored.

## 1. M1: Roles and the session

- [ ] 1.1 Add `Role` to memberships, the business-side membership item (written in one transaction with the user
  side), and the registry item with `OwnerCount`. Old memberships are backfilled as owners on first use (design O1).
  `seed` writes the new items. Verify: DynamoDB Local store tests for adding a member with a role; the
  transaction; listing a business's members; the backfill of an old membership; seed writing the registry.
- [ ] 1.2 Add `GET /api/session`, `role` on `/api/me`, `IMemberContext` and the `OwnerOnly` filter on settings saves
  and calendar changes (design O2). Verify: API tests for "Existing member", "Staff cannot save settings", the
  calendar endpoints refusing staff, and the session listing only the user's businesses.

## 2. M2: Platform admin

- [ ] 2.1 Add the admin item, the `grant-admin` and `revoke-admin` commands, and the `AdminOnly` filter (design O3, O7).
  Verify: "A business owner is refused" on every admin endpoint; "Admin granted from the command line" (the real
  command run); revoke taking effect on the next request.
- [ ] 2.2 Add the admin business endpoints: list, create, settings, phone number (design O3), with the audit lines.
  Verify: API tests for "Business created", "Id taken", admin settings saved as "the platform", the phone number
  routing calls to the new business, and "Audit line" (no address, no code); `docs/api.md` updated.

## 3. M3: Invitations

- [ ] 3.1 Add invitations: create, email, resend, revoke and list (design O1, O4), for admins and for owners on their
  own business. Verify: tests for "Invitation sent" (outbox email with the link), "Resent invitation", revoke, an
  owner unable to invite to another business, and a send failure shown as such.
- [ ] 3.2 Add preview and accept, with the transaction, the email match, the setting refused outside Development,
  and the rate limit. Verify: tests for "Owner joins" (and then isolation from another business), "Used link",
  "Expired link", "Wrong account", concurrent accepts with exactly one success, the generic message for every
  failure, 429 over the limit, and log lines without codes or addresses.

## 4. M4: Team

- [ ] 4.1 Add the team API (design O5). Verify: tests for "Staff invited", "Member removed" (next request 403), "Last
  owner kept" (including two owners removing each other at once), and "Members of another business are never
  listed".

## 5. M5: Dashboard

- [ ] 5.1 Start the dashboard from `/api/session`: the business switcher, the no-business message, role-aware
  navigation, and read-only settings for staff (design O6). Verify: Vitest tests for each start case, for staff
  seeing no Save on Settings, and for the switcher sending `X-Tenant-Id`.
- [ ] 5.2 Build `/join`. Verify: Vitest tests for signed-out redirect and return, accept landing on the overview,
  the generic failure, the wrong-account message, and the code removed from the address.
- [ ] 5.3 Build `/team`. Verify: Vitest tests for listing, inviting, resending, revoking, removing with confirmation,
  and the last-owner message.
- [ ] 5.4 Build `/admin`: the businesses list, create, and a business page with Settings (the shared editor),
  Phone number and Team tabs, and the one-time copy of a new invitation link. Verify: Vitest tests for each, and the
  accessibility test covers `/join`, `/team` and `/admin`.

## 6. M6: Documentation and verification

- [ ] 6.1 Document onboarding in `docs/onboarding.md` (create a business, invite, join, roles, admin commands), and
  update `docs/api.md` and `docs/local-development.md` (tokens with an email, `grant-admin`). Run the full quality
  gate, and the real flow locally: create a business in `/admin`, invite, accept with a second token, and check that
  the new owner sees only their business. Verify: all pass, and the results are recorded.
- [ ] 6.2 **Owner:** run the same flow in the browser: create a test business, invite yourself with a second token,
  join, and confirm you see only that business. Verify: the owner's result is recorded.
