## ADDED Requirements

### Requirement: People sign in on the hosted sign-in page
On the hosted platform, the dashboard SHALL send people to the identity provider's hosted sign-in page and receive
them back signed in, using the authorization code flow with PKCE. Passwords SHALL never pass through the dashboard or
the API.

#### Scenario: Signing in
- **GIVEN** an owner with an account
- **WHEN** they open the dashboard address
- **THEN** they are sent to the hosted sign-in page, and after signing in they see their business

#### Scenario: Invited by link
- **GIVEN** an invitation link
- **WHEN** the invited person opens it and creates their account on the hosted page
- **THEN** they come back to the join page and can accept the invitation, as their email address is verified

### Requirement: Tokens are checked at the edge and in the app
Each dashboard request SHALL carry the signed-in person's token. The API's gateway SHALL refuse a missing, expired
or foreign token before the function runs. The app SHALL check the same token again, and SHALL decide the business
from the person's membership as today.

#### Scenario: A token from elsewhere
- **WHEN** a request carries a token not issued by the platform's sign-in pool for the dashboard
- **THEN** it is refused with 401, and the function is not run

### Requirement: Development sign-in exists only locally
The development token page SHALL NOT be offered by the hosted dashboard, and development tokens SHALL NOT be
accepted by the hosted API.

#### Scenario: A development token in the pilot
- **WHEN** a request to the hosted API carries a token made with `dotnet user-jwts`
- **THEN** it is refused with 401

### Requirement: Signing out ends the session
Signing out SHALL clear the dashboard's stored token and end the hosted sign-in session, so that the next visit asks
for the password again.

#### Scenario: Shared computer
- **WHEN** a member signs out and someone else opens the dashboard on the same computer
- **THEN** the sign-in page asks for an account and a password
