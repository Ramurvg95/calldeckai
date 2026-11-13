## ADDED Requirements

### Requirement: The pilot runs at stable addresses
The hosted platform SHALL answer Vapi webhooks and dashboard requests at addresses that do not change between
deployments or when any one machine is off. The webhook address SHALL be set in Vapi once.

#### Scenario: The owner's laptop is off
- **GIVEN** the pilot is deployed and the Vapi number points to its webhook address
- **WHEN** a caller rings while the owner's laptop is off
- **THEN** the assistant answers and the call is stored, as it is locally

#### Scenario: Redeploying
- **WHEN** the owner deploys a new version
- **THEN** the webhook and dashboard addresses are unchanged, and nothing needs updating in Vapi

### Requirement: The infrastructure is defined as code and changed only on approval
The whole pilot SHALL be defined in code in the repository. It SHALL be checkable without an AWS account. It SHALL
be created or changed in AWS only by a deployment the owner runs or approves, and removable by one command. Removal
SHALL keep the data table and its data unless the owner chooses to delete them.

#### Scenario: Checked offline
- **WHEN** the build runs without AWS credentials
- **THEN** the infrastructure code compiles, the template is produced, and its tests pass

#### Scenario: Teardown
- **WHEN** the owner removes the stack
- **THEN** the function, the API, the website, the sign-in pool and the alarms are gone, and the data table remains

### Requirement: Secrets stay out of code and logs
Webhook secrets and provider credentials SHALL be kept in encrypted parameters. They SHALL be read when the function
starts, and SHALL never appear in the repository, the infrastructure code, the deployment template, environment
variables or logs.

#### Scenario: Looking at the template
- **WHEN** someone reads the deployment template
- **THEN** it names the parameters, but contains no secret value

### Requirement: The hosted platform refuses unreviewed safety rules
The hosted platform SHALL NOT start while any safety rule lacks its review record, as outside Development today.

#### Scenario: A rule not yet reviewed
- **GIVEN** a safety rule without `review.reviewedBy` and `review.reviewedOn`
- **WHEN** the function starts
- **THEN** it fails to start, and the log names the unreviewed rules

### Requirement: The pilot has least privilege and a cost ceiling
The function SHALL be allowed only what it needs:
- the one table and its index;
- the platform's own parameters;
- sending email from the configured sender;
- writing its logs.

The pilot SHALL have no always-on compute, no network gateway and no load balancer. Its concurrency SHALL be capped.
A budget alarm SHALL warn the owner by email.

#### Scenario: A bug tries another table
- **WHEN** the function tries to read a table other than its own
- **THEN** AWS refuses the request

#### Scenario: Spending goes over the budget
- **WHEN** the forecast monthly AWS cost passes the budget
- **THEN** the owner is emailed

### Requirement: Cold starts are measured against Vapi's limit
The time from a cold start to the answer of an assistant request SHALL be measured on the hosted platform. Real
calls' p50 and p95 SHALL be recorded, and compared with Vapi's 7.5-second limit for the assistant request.

#### Scenario: The first call after a quiet hour
- **WHEN** the first call in an hour arrives
- **THEN** the assistant request is answered within Vapi's limit, and its time is in the log
