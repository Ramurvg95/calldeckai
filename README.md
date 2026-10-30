# dispatch-ai

AI phone receptionist for local service businesses (plumbing, HVAC, electrical): it answers calls, runs each
trade's intake, screens for danger, books jobs or captures leads, and shows the owner a structured summary.

## Documentation

- [Architecture](docs/architecture.md): system overview, projects and how a call flows
- [Architecture decision records](docs/adr/README.md): ADRs 0001–0017, each with the alternatives considered
- [Telephony](docs/telephony.md): what Vapi alone supports, and what is deferred
- [Local development](docs/local-development.md): prerequisites, build and test, DynamoDB Local, User Secrets
- [Safety policy](docs/safety-policy.md): the platform safety rules and scripts, and how they are reviewed
- [API](docs/api.md): the dashboard API, the Vapi webhook and health; OpenAPI at `/openapi/v1.json` in Development
