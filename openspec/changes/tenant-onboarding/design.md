# Design: Business onboarding by invitation

## Context

See proposal.md (Why). Today:

- **Authentication.** JWT bearer, configured by `Authentication:Schemes:Bearer`, with `MapInboundClaims = false`, so
  `sub` stays `sub`. Locally `dotnet user-jwts` issues the tokens. Any OpenID Connect provider's access token works
  by configuration.
- **Membership.** `TenantMembershipFilter` reads the user's active memberships (`USER#{sub}` / `MEMBER#{tenant}`,
  platform items) and binds the request to one tenant: the only one, or the one named by `X-Tenant-Id` if the user
  is a member. There are no roles, and no list of a business's members.
- **Businesses.** They exist only through `seed`, which writes the profile, trade configuration, phone numbers and
  members. There is no list of businesses.
- **Email.** `IEmailSender` (folder, SES, fake) sends alert emails. Locally it writes to `outbox/`.
- **Settings.** The Settings page and `BusinessSettingsService` (business-settings) are reused for admin editing.

## Goals / Non-Goals

**Goals:**
- the platform owner sets up a business and invites its owner without touching a seed file;
- an invitation can only ever add its holder to one business with one role;
- owners manage their own team;
- the login service can be chosen later without changing this code;
- everything works locally without AWS.

**Non-Goals:** the production sign-in page, self-service sign-up, billing, more roles, SES in AWS.

## Decisions

### O1. Data

All new items are in the existing single table.

| Item | PK / SK | Attributes | Notes |
|---|---|---|---|
| Business registry | `TENANT#{id}` / `TENANT` | Name, CreatedAtUtc, CreatedBy, OwnerCount; `GSI1PK = TENANTS`, `GSI1SK = {lowercase name}#{id}` | One query lists businesses by name. `OwnerCount` guards the last owner (O5). |
| Platform admin | `USER#{sub}` / `ADMIN` | GrantedAtUtc | Written only by `grant-admin`. |
| Membership (user side, exists) | `USER#{sub}` / `MEMBER#{tenant}` | + **Role** (`owner`/`staff`) | A missing Role means owner (made before roles). |
| Membership (business side, new) | `T#{tenant}` / `MEMBER#{sub}` | Role, Email, JoinedAtUtc, Active | Lets the Team page list members with one query. Written together with the user side in one transaction. |
| Invitation (lookup) | `INVITE#{sha256(code)}` / `INVITE` | TenantId, InviteId, Status, ExpiresAtUtc, `ExpiresAt` (TTL, +30 days) | Found by the code's hash only. |
| Invitation (business side) | `T#{tenant}` / `INVITE#{inviteId}` | Email, Role, Status, SentAtUtc, ExpiresAtUtc, CodeHash, CreatedBy | Listed on the Team page and in the admin area. |

*Found during implementation (task 1.1):* the business-side items cannot be tenant items (`T#{tenant}`). A
transaction goes through one guarded table, and the tenant table refuses `USER#` keys while the platform table refuses
`T#` keys. So the business side, the registry and the invitations are **platform items**, and the platform table now
also allows the prefixes `TENANT#` and `REGISTRY#`:

| Item | PK / SK |
|---|---|
| Membership (business side) | `TENANT#{tenant}` / `MEMBER#{sub}` |
| Invitation (business side) | `TENANT#{tenant}` / `INVITE#{inviteId}` |
| Business registry | `REGISTRY#TENANTS` / `{tenantId}` (one partition, no GSI1: platform items are never indexed there) |

- **Keys come from the tenant context.** The membership store builds every `TENANT#` key from the tenant context,
  never from a request value or a parameter, which keeps the architecture rule that store methods take no tenant id.
- **The registry is cross-tenant by design**, used only by the admin area and seed. It takes tenant ids and is not a
  "Store".
- **Two kinds of removal.** `DeactivateMemberAsync` keeps its old behaviour (it removes even the last owner, and only
  keeps the count right). `RemoveMemberAsync` is the Team page's removal, with the last-owner guard.

- **Code:** 32 random bytes (`RandomNumberGenerator`), base64url. Only its SHA-256 is stored. With 256 bits,
  guessing is not a practical threat, and the lookup needs no secret salt.
- **Status:** `pending`, `accepted`, `revoked`. Expiry is computed from `ExpiresAtUtc`, never left to TTL deletion
  (DynamoDB deletes late).
- **Old memberships:** memberships made before this change have no business-side item. When the membership filter
  finds an active membership without a Role, it writes the missing pieces once:
  - the business-side item, as owner;
  - the business registry item, if missing;
  - `OwnerCount`.

  Only the demo data is affected.

### O2. Who is calling

A new endpoint `GET /api/session` needs only a valid token, with no membership filter:

```json
{ "userId": "…", "platformAdmin": false, "businesses": [ { "tenantId": "rapid-plumbing", "name": "Rapid Plumbing", "role": "owner" } ] }
```

The dashboard calls it first:
- **No businesses:** if the user is a platform admin, the dashboard goes to `/admin`. Otherwise it shows "You are not
  a member of a business yet. Open the invitation link you were sent."
- **One business:** the dashboard opens it.
- **Several:** a switcher in the sidebar chooses one (the existing `X-Tenant-Id`).

`TenantMembershipFilter` also sets the member's role in a scoped `IMemberContext`. An `OwnerOnly` endpoint filter
answers 403 to staff. It is applied to:
- `PUT /api/settings`;
- the calendar's `POST /connect`, `PUT` and `DELETE`;
- the team-changing endpoints.

`/api/me` gains `role`.

### O3. Admin API

`/api/admin`, behind an `AdminOnly` filter. The filter checks the `USER#{sub}` / `ADMIN` item on every request
(consistent read), so a revoked admin loses access at once.

| Endpoint | Does |
|---|---|
| `GET /api/admin/businesses` | List (name, id, member count, owner joined?, phone number, created). |
| `POST /api/admin/businesses` | Create: `{ id, name, timeZone, trades }`. The settings start from these, plus defaults: Mon–Fri 08:00–17:00, the greeting "Thanks for calling {name}. How can I help?", an empty service area, and no alert addresses. 409 if the id exists (conditional put on the registry item). |
| `GET`/`PUT /api/admin/businesses/{id}/settings` | The Settings API for that business. The tenant context is set from the route, only inside the admin filter. Saved with `UpdatedBy = platform:{sub}`, which members see as "the platform". |
| `PUT /api/admin/businesses/{id}/phone-number` | Assign a Vapi number (the existing `PhoneNumberService`). |
| `GET /api/admin/businesses/{id}/team` | Members and invitations. |
| `POST /api/admin/businesses/{id}/invitations` | `{ email, role }`. Creates and emails an invitation. |
| `POST /api/admin/businesses/{id}/invitations/{inviteId}/resend` | Sends a new code. The old one stops working. |
| `DELETE /api/admin/businesses/{id}/invitations/{inviteId}` | Revoke. |

- **Audit:** every action logs
  `Admin {AdminId} {Action} for business {TenantId}` plus details such as the role or the fields changed. Never an
  email address or a code.
- **Trade configuration:** a new business gets the platform's default trade configuration. Per-business trade
  settings, such as the gate-code question, stay in seed files (out of scope, as in business-settings).

### O4. Invitations and joining

**Creating** (admin, or an owner on the Team page for their own business):
1. Validate the email (the same rule as alert addresses) and the role.
2. Write both invitation items in one transaction.
3. Send the email through `IEmailSender`. It contains:
   - "You're invited to join {business} on Dispatch AI as {role}";
   - the link `{Dashboard:BaseUrl}/join?code=…`;
   - the expiry date;
   - "If you didn't expect this, ignore it."

   A sending failure leaves the invitation pending and is shown in the admin area or on the Team page, so it can be
   re-sent.

**Joining:**
- `GET /api/invitations/preview?code=` needs a token but no membership. It returns
  `{ business, role, expiresAtUtc }` or the generic failure.
- `POST /api/invitations/accept { code }` needs a token but no membership. It answers `200 { tenantId }` or 400 with
  the generic message: "This invitation link is not valid. It may have been used, revoked or expired. Ask for a new
  one."
- Accept is one DynamoDB transaction:
  1. update the lookup item: `Status = accepted`, with the condition `Status = pending AND ExpiresAtUtc > :now`;
  2. update the business-side invitation;
  3. put both membership items, with the role;
  4. increment `OwnerCount` for an owner.

  Two people accepting at once: exactly one succeeds. A user who is already a member is updated to the invited role
  only if it is higher.
- **Email match:** when the token has `email` and `email_verified: true`, it must equal the invitation's address,
  ignoring case. Otherwise the answer is 400 "Sign in with {masked address} to accept", and the invitation stays
  pending.

  When the token has no verified email, acceptance is allowed only if `Invitations:AllowUnverifiedEmail` is true. It
  is true in Development, where `user-jwts` tokens have no email. In any other environment, startup refuses true.
- **Rate limit:** preview and accept share a fixed window of 10 requests a minute per user and per IP. Over the limit
  gives 429.
- **Logs:** the invite id and the tenant only.

*Found during implementation (task 3.2):*
- **Per-user limit.** ASP.NET's per-endpoint rate-limit policy takes one partition key, so the limit is **per
  signed-in user**, not also per IP. With 256-bit codes, guessing is not practical either way.
- **Pipeline order.** The rate limiter ran before authentication, so every request looked anonymous and all users
  shared one limit. Authentication now runs first. The test "Too many attempts are refused" checks that another user
  is not limited.
- **Two safeguards.** Both the lookup item and the business-side record carry the "still pending and not expired"
  conditions, so either one alone refuses a used, revoked or expired code.

### O5. Team (owners)

Under `/api/team` (membership filter, then `OwnerOnly` for changes):
- `GET`: members (email, role, joined, you) and pending invitations.
- `POST /invitations`: as admin, but for the owner's own business only.
- Resend and revoke, as admin.
- `DELETE /members/{sub}`: sets both membership items inactive. For an owner it decrements `OwnerCount`, with the
  condition `OwnerCount > 1`, so two owners cannot remove each other into zero. The last owner gives 409.

Staff see the Team page read-only. It is hidden in their sidebar, and its changes give 403.

### O6. Dashboard

- **Start-up:** the session loads `/api/session` (O2). The sidebar shows Team for owners, Admin for platform admins,
  and the business switcher when there are several.
- **`/join?code=`:**
  - Not signed in: the page goes to sign-in and comes back.
  - Signed in: "You're invited to join Rapid Plumbing as owner", with Accept and the expiry date. After accepting,
    the session selects that business and the page goes to the overview.
  - The code is kept only in the address and in memory, never in storage, and is removed from the address after
    accepting.
- **`/team`:** a members table, the pending invitations (resend, revoke), "Invite someone" (email and role), and
  remove with an in-page confirmation.
- **`/admin`:** the businesses table and "Create business". A business page has tabs:
  - **Settings:** the Settings editor component, pointed at the admin endpoints;
  - **Phone number;**
  - **Team and invitations.**
- **Sign-in in development:** unchanged (paste a token). `docs/local-development.md` shows how to make tokens for a
  new person, with an email if wanted:
  `dotnet user-jwts create --name new-owner --claim email=owner@rapid.example --claim email_verified=true`.
  The production sign-in page is out of scope. A production build still says sign-in is not configured.

### O7. Commands

- `grant-admin <sub>` and `revoke-admin <sub>`: Development only, like `seed`.
- `seed` also writes the registry item and both membership items, with the owner role.

## Risks / Trade-offs

- **[A forwarded invitation email lets someone else join]** → With a verified-email login, the address must match.
  Without one (local development only), the link is the credential. It is one-time, expires in 7 days, can be
  revoked, and shows who accepted it on the Team page.
- **[A platform admin can see every business]** → That is the role. It is granted only from the command line, checked
  on every request, and audited per action. Admin access to a business is through `/api/admin/businesses/{id}` only,
  never by adding the admin as a member.
- **[The production login is not chosen]** → Nothing here depends on the provider beyond standard `sub`, `email` and
  `email_verified` claims. Choosing it is its own change, with AWS or vendor approval.
- **[Invite email lands in spam]** → The admin area shows the invitation, and the admin can copy the link once, right
  after creating it, to send another way. The link is shown only in that response and never again.

## Migration Plan

Additive. Old memberships are owners and get their missing items on first use (O1). Nothing to run. Re-seeding is
optional.
