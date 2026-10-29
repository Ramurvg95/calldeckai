# Local development

Stage 1 of the hosting plan: everything runs on your machine. No AWS account, AWS credentials or AWS resources
are needed to build, run or test the system.

Development happens **inside WSL 2 (Ubuntu 24.04)** on Windows. All commands are **bash, run inside Ubuntu**,
unless marked PowerShell. They were last verified on 2026-10-28.

## Why WSL

Windows **Smart App Control** blocks programs and DLLs that Microsoft's reputation service doesn't recognise, and
every fresh build produces new, unknown files. On Windows, `dotnet test` and `dotnet run` failed intermittently
with "An Application Control policy has blocked this file". Turning Smart App Control off cannot be undone without
resetting the PC.

WSL 2 runs a real Linux kernel in a lightweight virtual machine. Linux builds there are not checked by Smart App
Control, so Windows keeps its protection. A second benefit: AWS Lambda also runs Linux.

## 1. One-time setup

### 1.1 WSL and Ubuntu (PowerShell)

1. Install WSL. Installing it needs administrator approval, so run this from an **elevated** PowerShell:

   ```powershell
   winget install --id Microsoft.WSL --source winget --exact
   wsl --install --no-distribution   # enables the Virtual Machine Platform feature; restart if Windows asks
   ```

2. Install Ubuntu from a normal PowerShell:

   ```powershell
   wsl --install -d Ubuntu-24.04 --no-launch
   wsl -d Ubuntu-24.04               # first start: create your Linux username and password, then `exit`
   ```

   Choose a strong Linux password. It protects `sudo` inside Ubuntu.

### 1.2 Tools inside Ubuntu

```bash
sudo apt-get update
sudo apt-get install -y openjdk-21-jre-headless unzip   # Java for DynamoDB Local
git config --global user.name  "Your Name"
git config --global user.email "you@example.com"
```

`curl`, `git`, `libicu` and `tzdata` are already part of Ubuntu 24.04. .NET needs them.

### 1.3 Get the code

Keep the repository in the **Linux** file system (`~/src`), not under `/mnt/c`. Files under `/mnt/c` are much
slower to build from, and come with Windows line endings and permissions.

```bash
mkdir -p ~/src && cd ~/src
git clone <repository-url> dispatch-ai
cd dispatch-ai
```

`.gitattributes` makes Git store and check out text files with LF line endings on every OS.

### 1.4 .NET SDK

The SDK version is pinned in `global.json`. Microsoft's install script reads it from there and installs it for
your user only (`~/.dotnet`, no `sudo`):

```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --jsonfile ~/src/dispatch-ai/global.json --install-dir ~/.dotnet
cat >> ~/.bashrc <<'EOF'

# .NET SDK (installed per-user by dotnet-install.sh)
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"
EOF
source ~/.bashrc
dotnet --version    # expect: the version in global.json
```

When `global.json` moves to a newer SDK, run the two `dotnet-install` lines again.

### 1.5 Node.js and OpenSpec

Node.js is needed for the dashboard (`web/`, from milestone M8) and for the **OpenSpec** CLI, which tracks the
specs and tasks in `openspec/`. Install Node per user with nvm (no `sudo`):

```bash
curl -fsSL https://raw.githubusercontent.com/nvm-sh/nvm/v0.40.8/install.sh -o /tmp/nvm-install.sh
bash /tmp/nvm-install.sh
source ~/.bashrc
nvm install 24.16.0 && nvm alias default 24.16.0
npm install -g @fission-ai/openspec@1.15.0
openspec --version    # expect: 1.15.0
```

### 1.6 VS Code and Claude Code

1. In VS Code on Windows, install the **WSL** extension (`ms-vscode-remote.remote-wsl`).
2. Open the project inside Ubuntu, either by running `code ~/src/dispatch-ai` in an Ubuntu terminal, or with
   **WSL: Open Folder in WSL…** from the Command Palette. The bottom-left corner then shows `WSL: Ubuntu-24.04`.
3. VS Code installs its extensions (C#, Claude Code) inside WSL the first time. Its integrated terminal is an
   Ubuntu bash shell. Run Claude Code from there.

## 2. Build and test

From the repository root:

```bash
dotnet build DispatchAi.slnx
dotnet test --solution DispatchAi.slnx
```

- Warnings are errors (`Directory.Build.props`). A build with any warning fails.
- `dotnet test` runs in **Microsoft.Testing.Platform** mode (`global.json`), which needs `--solution` (or
  `--project`). `dotnet test DispatchAi.slnx` without the flag is rejected.
- To run one project: `dotnet test --project tests/DispatchAi.LambdaTests`.
- To see each test and any output it writes (for example the Lambda start-up timing), add `--output detailed`.
- Exit code `8` means "zero tests ran". A project with no tests yet is temporarily allowed to report this
  (see the comment in its `.csproj`).

## 3. Run the API locally

```bash
dotnet run --project src/DispatchAi.Api --urls http://localhost:5099
```

In a second terminal, in Ubuntu or in Windows PowerShell (WSL forwards `localhost` to Windows):

```bash
curl -i http://localhost:5099/health   # expect: HTTP/1.1 200 OK ... Healthy
```

You can also open `http://localhost:5099/health` in a Windows browser. Stop the API with `Ctrl+C`.

The same build also runs in AWS Lambda. The Lambda adapter only activates when the `AWS_LAMBDA_FUNCTION_NAME`
environment variable is set, which AWS does inside Lambda. Never set that variable locally, except in
`tests/DispatchAi.LambdaTests`, where it is set on purpose.

## 4. Local database: DynamoDB Local

The application uses Amazon DynamoDB (design decision D7). Locally it uses **DynamoDB Local**, a free emulator
from AWS that runs on your machine and never contacts AWS. Choose **one** option. All of them listen on
`http://localhost:8000`.

> **Integration tests need DynamoDB Local running.** If it isn't, the persistence tests stop straight away with
> the start command and a pointer to this section. To use a different endpoint, set `DISPATCH_DYNAMODB_URL`
> (for example `http://localhost:8001`).

### Option A (recommended): Java in Ubuntu

1. Java and `unzip` are installed in section 1.2.
2. Download and verify DynamoDB Local v3 into `~/tools`, outside the repository:

   ```bash
   mkdir -p ~/tools/dynamodb-local && cd ~/tools/dynamodb-local
   curl -fsSLO https://d1ni2b6xgvw0s0.cloudfront.net/v3.x/dynamodb_local_latest.zip
   curl -fsSLO https://d1ni2b6xgvw0s0.cloudfront.net/v3.x/dynamodb_local_latest.zip.sha256
   sha256sum -c dynamodb_local_latest.zip.sha256    # must print: dynamodb_local_latest.zip: OK
   unzip -oq dynamodb_local_latest.zip
   ```

3. Start it:

   ```bash
   cd ~/tools/dynamodb-local
   java -Djava.library.path=./DynamoDBLocal_lib -jar DynamoDBLocal.jar -inMemory -sharedDb -port 8000 -disableTelemetry
   ```

   - `-inMemory` keeps nothing on disk, which is what tests want.
   - **`-sharedDb` matters.** Without it, DynamoDB Local keeps a separate database for each access key and
     region. The app (key `dynamodblocal`) and the `curl` check below (key `dummy`) would then see different
     tables, and you could wrongly conclude the app wrote nothing.
   - To keep data between restarts while developing, replace `-inMemory` with `-dbPath <folder>`. If the folder is
     inside the repository, use `.dynamodb/`, which is git-ignored.

4. Check that it is answering. Run this from a second terminal. The credentials are deliberately fake:
   DynamoDB Local doesn't check signatures.

   ```bash
   curl -s http://localhost:8000 -X POST \
     -H 'Content-Type: application/x-amz-json-1.0' \
     -H 'X-Amz-Target: DynamoDB_20120810.ListTables' \
     -H 'X-Amz-Date: 20260101T000000Z' \
     -H 'Authorization: AWS4-HMAC-SHA256 Credential=dummy/20260101/us-east-1/dynamodb/aws4_request, SignedHeaders=host;x-amz-date, Signature=dummy' \
     -d '{}'
   # expect: {"TableNames":[]}   (or ["dispatch-dev"] once you have run init-table, below)
   ```

   Stop DynamoDB Local with `Ctrl+C` in its terminal.

5. Create the application's development table. This is idempotent, so running it again is harmless:

   ```bash
   cd ~/src/dispatch-ai
   dotnet run --project src/DispatchAi.Api -- init-table
   # expect: Table 'dispatch-dev' created and ready.   (or "already exists and is ready.")
   ```

   The table name and endpoint come from `src/DispatchAi.Api/appsettings.Development.json`. Integration tests
   don't use this table: each test class creates and deletes its own uniquely named one.

6. Load the demo business, "Demo Home Services": a profile with plumbing, HVAC and electrical, a phone-number
   mapping, and the dashboard user `dev-owner`. Running it again changes nothing:

   ```bash
   dotnet run --project src/DispatchAi.Api -- seed seed/demo-tenant.json
   # expect: Seeded 'Demo Home Services' (tenant d3e0a000...): profile with plumbing, hvac, electrical; ...
   ```

   The seed is checked completely before anything is written. If it reports errors, nothing was saved.
   `seed/demo-tenant.json` contains no secrets. Its phone number is a placeholder until you have a real Vapi number
   (task 6.1). With `-inMemory`, the table and the demo data disappear when DynamoDB Local stops, so repeat steps
   5 and 6 after each restart.

### Option B: Docker Desktop

Requires Docker Desktop with WSL integration enabled for Ubuntu-24.04:

```bash
docker run --rm -p 8000:8000 amazon/dynamodb-local:latest -jar DynamoDBLocal.jar -inMemory -sharedDb -disableTelemetry
```

### Option C: LocalStack

LocalStack emulates many AWS services, including DynamoDB. It is heavier than this project needs and is not
recommended. Use it only if you already run it, and point the application at its DynamoDB endpoint instead of
port 8000.

### Credentials for DynamoDB Local

DynamoDB Local accepts **any** access key and region. They must not be real. The application will supply fixed
dummy values when it is configured for a local endpoint (task 2.1). Never put real AWS keys in this repository,
in `appsettings*.json` or in User Secrets for local work.

### Known differences from real DynamoDB

These come from the AWS documentation:

- It never throws `TransactionConflictException`. Booking-conflict handling is covered by a test double, plus a
  cloud smoke test in Stage 2 (design decision D13).
- Point-in-time recovery is not supported.
- Table names are case-insensitive.

## 5. Secrets: .NET User Secrets

Secrets (for example the Vapi webhook secret, from milestone M5) are never committed. Locally they live in .NET
User Secrets. These are stored in your Linux home folder under
`~/.microsoft/usersecrets/<UserSecretsId>/secrets.json`, outside the repository, and are loaded automatically when
the API runs in the `Development` environment.

```bash
dotnet user-secrets list --project src/DispatchAi.Api
dotnet user-secrets set "Example:Key" "example-value" --project src/DispatchAi.Api
dotnet user-secrets remove "Example:Key" --project src/DispatchAi.Api
```

The exact secret names are documented in the task that introduces each secret. User Secrets are not encrypted.
They protect against accidental commits, not against someone with access to your account.

## 6. Working without AWS

Nothing in Stage 1 calls AWS, and the automated tests must pass with no AWS configuration at all (spec
`platform-operations`). To check that your shell has no AWS configuration that could leak into a run:

```bash
env | grep '^AWS_' || echo "no AWS_ variables"   # expect: no AWS_ variables
ls ~/.aws 2>/dev/null || echo "no ~/.aws folder"  # expect: no ~/.aws folder (or credentials you never use here)
```

## 7. Live calls through Vapi (from milestone M5)

Vapi must reach your local API over public HTTPS. From milestone M5 you will run a development tunnel
(Cloudflare quick tunnel, ngrok or VS Code Dev Tunnels) that forwards to `http://localhost:5099`. Setup steps
are added to this document in task 6.1. Only expose the API through the tunnel while you are actively testing.

## 8. Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `dotnet: command not found` | `~/.bashrc` hasn't been reloaded | `source ~/.bashrc`, or open a new terminal |
| `Permission denied` when running the API | Build output lost its executable bit (for example after a recursive `chmod`) | `find . -type d \( -name bin -o -name obj \) -prune -exec rm -rf {} +`, then rebuild |
| Builds are very slow, or files show as changed with no visible difference | The repository is under `/mnt/c` | Clone it into `~/src` (section 1.3) |
| `An Application Control policy has blocked this file` | You ran `dotnet` on Windows instead of in Ubuntu | Run it in an Ubuntu terminal or VS Code's WSL window |
| `dotnet test` exits with code 8 | A test project ran zero tests | Expected only for projects that have no tests yet |
| `Testing with VSTest target is no longer supported` | `global.json` is missing or not picked up | Run commands from the repository root |
| DynamoDB Local: `Address already in use` | Port 8000 is taken | Stop the other process, or use `-port 8001` and point the app at it |
| `java: command not found` | Java isn't installed in Ubuntu | Section 1.2 |
