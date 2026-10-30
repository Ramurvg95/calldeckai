# Spec Delta

## Purpose

Ensures one build of the backend runs locally and on AWS Lambda behind API Gateway, that day-to-day development and automated tests need no paid AWS resources, and that cost and free-tier assumptions are documented and verifiable before any cloud deployment.

## ADDED Requirements

### Requirement: The API is Lambda-compatible
The same API build SHALL serve requests both on a local web server and when invoked as an AWS Lambda function with API Gateway HTTP API (payload format 2.0) events. Behaviour SHALL be the same in both. Hosting-specific code SHALL be limited to startup configuration.

#### Scenario: Health check through a Lambda event
- **GIVEN** an API Gateway HTTP API v2 event for `GET /health`
- **WHEN** it is passed to the Lambda entry point in an offline test harness
- **THEN** the response has status 200

#### Scenario: Webhook authentication through a Lambda event
- **GIVEN** an API Gateway v2 event for `POST /webhooks/vapi` without the credential header
- **WHEN** it is passed to the Lambda entry point
- **THEN** the response has status 401

### Requirement: Startup work is bounded for cold starts
Startup SHALL NOT perform network calls other than loading configuration and secrets. It SHALL load and validate the platform workflow and safety definitions once per process. The time from process start to the first served request SHALL be measured and reported.

#### Scenario: Cold-start measurement recorded
- **WHEN** the offline Lambda harness test runs
- **THEN** the measured time to the first handled request is written to the test output

### Requirement: Local development needs no paid AWS resources
Building, running and testing the full system SHALL be possible without AWS credentials or any AWS resources. It SHALL use a local database emulator and, for live voice tests only, a development tunnel. The documentation SHALL describe at least two ways to run the local database.

#### Scenario: Test suite without AWS
- **GIVEN** a machine with no AWS credentials configured and the local database emulator running
- **WHEN** the full automated test suite runs
- **THEN** every test passes and no request is sent to an AWS endpoint

#### Scenario: Missing emulator gives a clear error
- **GIVEN** the local database emulator is not running
- **WHEN** integration tests start
- **THEN** they fail fast with a message explaining how to start the emulator

### Requirement: Cost and eligibility assumptions are documented
The repository SHALL contain a cost document. For each AWS service and each external service, it SHALL list:
- the pricing unit;
- the price and its source;
- the date it was verified;
- free-tier or credit eligibility, stated separately from the ongoing price;
- whether the item has a fixed monthly cost.

Assumptions that have not been verified SHALL be labelled as such.

#### Scenario: Document lists eligibility separately
- **WHEN** the cost document is reviewed
- **THEN** every AWS line item has separate "ongoing price" and "free tier / credits" entries and a verification date

#### Scenario: No always-on resource without justification
- **WHEN** the Stage 2 pilot architecture section is reviewed
- **THEN** it contains no NAT gateway, load balancer, EC2 or ECS compute, provisioned concurrency or always-on database instance, unless a documented requirement justifies it
