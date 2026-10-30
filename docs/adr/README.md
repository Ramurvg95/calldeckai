# Architecture decision records

Each ADR records one decision from the design of change `mvp-first-call-journey`: the context, the decision, the
alternatives considered and the consequences. A changed decision gets a new ADR that supersedes the old one; accepted
ADRs are not rewritten.

| ADR | Decision |
|---|---|
| [0001](0001-modular-monolith.md) | Modular monolith with four projects |
| [0002](0002-single-vapi-webhook.md) | A single Vapi webhook routed by message type |
| [0003](0003-telephony-vapi-only.md) | Telephony through Vapi only for the MVP |
| [0004](0004-assistant-per-call.md) | The assistant is built per call through `assistant-request` |
| [0005](0005-webhook-authentication.md) | Webhook authentication with a shared secret header |
| [0006](0006-tenant-isolation.md) | Tenant isolation in DynamoDB |
| [0007](0007-database-dynamodb.md) | Database is DynamoDB (on-demand, single table) |
| [0008](0008-scheduling.md) | Internal scheduling with a pure slot calculator |
| [0009](0009-assistant-tools.md) | Tools exposed to the assistant |
| [0010](0010-prompt-structure.md) | Prompt structure |
| [0011](0011-hosting-strategy.md) | Staged hosting strategy |
| [0012](0012-dashboard-authentication.md) | Dashboard authentication with JWT bearer and memberships |
| [0013](0013-testing-strategy.md) | Testing strategy |
| [0014](0014-observability.md) | Observability |
| [0015](0015-trade-intake-architecture.md) | Data-driven trade intake with a deterministic engine |
| [0016](0016-safety-policy.md) | Platform-owned safety policy, enforced by the backend |
| [0017](0017-development-environment-wsl.md) | Development in WSL 2 (Ubuntu 24.04) |
