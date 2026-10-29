# ADR 0017: Development in WSL 2 (Ubuntu 24.04)

- **Status:** Accepted, 2026-10-28
- **Design reference:** `openspec/changes/mvp-first-call-journey/design.md`, D17. Setup steps are in
  [local-development.md](../local-development.md).

## Context

The owner's Windows 11 PC has **Smart App Control** enforcing. The Windows code-integrity log (events 3077 and
3033) showed it blocking `dotnet.exe` from loading freshly built test DLLs, and `dotnet test` results changed from
run to run. Windows warns that turning Smart App Control off cannot be undone without resetting the PC.

## Decision

- Build, run and test inside **WSL 2 with Ubuntu 24.04 LTS**.
- Keep the repository in the Linux file system at `~/src/dispatch-ai`.
- Install per user, without `sudo`:
  - .NET with Microsoft's `dotnet-install.sh`, which reads the version from `global.json`;
  - Node with nvm.
- Install OpenJDK 21 with apt, for DynamoDB Local.
- Edit through VS Code's WSL mode.
- `.gitattributes` enforces LF line endings.

Verified 2026-10-28: three consecutive clean build-and-test rounds passed with no blocks, and the API ran in WSL
and was reached from Windows at `localhost`.

## Alternatives considered

- **Turn Smart App Control off.** The simplest fix, but irreversible on this machine without resetting Windows,
  and it removes a protection layer.
- **Launch tests through the signed `dotnet` host.** Tried in task 1.3. The DLLs themselves were still blocked.
- **A cloud development environment (GitHub Codespaces or a dev container).** Same isolation, but it adds cost
  and an external dependency.

## Consequences

- Windows keeps Smart App Control.
- Builds and tests run on Linux, like the AWS Lambda runtime, so Linux-only problems show up early.
- Commands are bash, and the guide documents each one.
- The old Windows copy at `C:\GIT\dispatch-ai` is no longer the working copy.
