# Onboarding a business

How the platform owner sets up a business and gets its people in. Each person sees only the businesses they were
invited to (change `tenant-onboarding`; API details in [api.md](api.md)).

## Who is who

| Who | Can | Granted by |
|---|---|---|
| **Platform admin** (you) | Create businesses, edit any business's settings, assign phone numbers, invite people to any business. Opens `/admin`. | The developer command `grant-admin`, only. No web page can grant it. |
| **Owner** | Everything in their own business: calls, settings, calendar, team. | An invitation with role owner. |
| **Staff** | Calls, overview and calendar in their own business. Settings and team read-only. | An invitation with role staff. |

Being a platform admin does not make you a member of any business. You reach businesses only through the admin area,
and every admin change is logged as `Admin {you} {action} for business {id}`.

## Set up a business

1. **Become an admin** (once, locally):
   ```bash
   dotnet run --project src/DispatchAi.Api -- grant-admin platform-owner
   # 'platform-owner' is now a platform admin: they can open the admin area and every business in it.
   ```
   Sign in to the dashboard with a token for that name (see [local-development.md](local-development.md)).
2. **Create the business.** In `/admin`, "Create a business", enter:
   - the name;
   - an id (lowercase, for example `rapid-plumbing`; it cannot change later);
   - the time zone;
   - the services.

   It starts open Mon–Fri 08:00–17:00, with the greeting "Thanks for calling {name}. How can I help?".
3. **Fill in its settings.** On the business's page, the Settings tab is the same editor the owner will see. Members
   see your saves as "Last saved … by Dispatch AI".
4. **Assign its phone number.** On the Phone number tab, enter the Vapi number and its Vapi phone number id. Calls to
   that number now reach this business.
5. **Invite the owner.** On the Team and invitations tab, enter their email (the role is owner by default).
   - They get an email with a join link. Locally, the email is written to `src/DispatchAi.Api/outbox/`.
   - The link is also shown to you **once**, so you can pass it on another way if the email does not arrive.

## Joining

- **The person opens the link** (`/join?code=…`). If they are not signed in, they sign in first and come back to it.
- **They accept** and land on their business's overview.
- **From then on, they see only that business.** If they belong to several, a switcher in the sidebar chooses one.

| A link… | Rule |
|---|---|
| Uses | Works once. |
| Lifetime | Expires after 7 days. |
| Re-send | A new link; the old one stops working. |
| Revoke | Stops it working. |
| Wrong account | When the login service gives a verified email, the link works only for the invited address. |
| Bad link | Unknown, used, revoked and expired links all get the same message, so links cannot be probed. |
| Guessing | Attempts are limited to 10 a minute per person. |

Only a SHA-256 hash of each link's code is stored. Codes and email addresses never appear in the logs.

## The owner's team

The Team page (`/team`, in the owner's sidebar):
- lists the members and the invitations;
- invites staff, or another owner;
- re-sends or revokes invitations;
- removes members, after asking. A removed person loses access on their next click.

A business always keeps at least one owner: the last owner cannot be removed, even by two owners removing each other
at the same moment.

## Not yet

- **Production sign-in.** Locally, people sign in by pasting a development token. Choosing the login service (Cognito
  or another OpenID Connect provider) and its sign-in page is a separate change. It needs AWS or vendor approval.
  The API is already provider-neutral: it reads the standard `sub`, `email` and `email_verified` claims.
- **Invitation emails through SES**, once deployed. Locally they go to `outbox/`.
- **Changing a member's role** in place. For now, remove the member and invite them again.
- **Per-business trade questions**, such as the gate-code question. They still come from seed files.
