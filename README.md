# dispatch-ai

An AI phone receptionist for local service businesses: plumbing, HVAC and electrical. A caller phones the
business, a Vapi voice assistant runs that trade's intake, screens for danger, and books a job or captures a lead
through this .NET backend. The owner then sees a structured summary in a web dashboard.

**Status:** early development. Milestone M0 (repository foundation) is in progress, and nothing is deployed.

## Documentation

- [Local development](docs/local-development.md): set up WSL, build, test and run locally.
- [Architecture overview](docs/architecture.md): components, call flow, layers, hosting stages.
- [Architecture decision records](docs/adr/): one file per decision, each with the alternatives considered.
- [Telephony](docs/telephony.md): what Vapi provides on its own, and what needs an external provider.
- [Cost assumptions](docs/cost-assumptions.md): every AWS and Vapi price, its source, free-tier status and
  whether it is fixed.
- Specs and the implementation plan: `openspec/changes/mvp-first-call-journey/` (proposal, specs, design,
  tasks).

## Quick start

Inside WSL (Ubuntu), from the repository root, once the setup in
[local-development.md](docs/local-development.md) is done:

```bash
dotnet build DispatchAi.slnx
dotnet test --solution DispatchAi.slnx
dotnet run --project src/DispatchAi.Api --urls http://localhost:5099   # then open http://localhost:5099/health
```

## Technology

- C# on .NET 10, ASP.NET Core, xUnit v3.
- Amazon DynamoDB, with DynamoDB Local for development.
- AWS Lambda + API Gateway for the planned pilot.
- Vapi for voice.
- React, TypeScript, Vite and Tailwind for the dashboard (planned).
