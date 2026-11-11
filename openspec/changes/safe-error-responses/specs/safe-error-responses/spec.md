# Spec Delta

## Purpose

An unhandled error never returns details that could include secrets, in any environment.

## ADDED Requirements

### Requirement: Unhandled errors get a generic answer
An unhandled error SHALL be answered with 500 and the problem details title "An unexpected error occurred.", with no
exception text, stack trace or request headers, in every environment including Development. The exception SHALL be
logged with the request's method and path, and never its headers or body.

#### Scenario: Webhook secret not echoed
- **GIVEN** the API is running in Development with a setting missing, so handling a request throws
- **WHEN** a webhook request with the `X-Vapi-Secret` header arrives
- **THEN** the response is 500 with the generic title, and contains neither the secret nor any request header

#### Scenario: Bearer token not echoed
- **WHEN** a dashboard request with a bearer token fails with an unhandled error
- **THEN** the response contains neither the token nor the word "Authorization"
