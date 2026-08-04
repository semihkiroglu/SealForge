# Local Development & Debugging

SealForge has four components that run together:

| Component | Role | How to debug |
|---|---|---|
| **PostgreSQL 16** | Database | Docker container (always) |
| **nginx** | nginx TLS termination | Docker container |
| **sealforge-web** | Blazor Server UI + REST API | VS F5 / `dotnet run` |
| **sealforge-worker-jsign** | Background signing worker | Docker container (or `dotnet run`) |

The worker needs a PKCS#11 token — a hardware HSM in production, SoftHSM in development.
`docker-compose.yml` defaults to production HSM paths but **all paths and env vars are
overridable via `.env`** so you can point them at SoftHSM for local dev.

---

## Table of Contents

- [Architecture (debug view)](#architecture-debug-view)
- [Prerequisites](#prerequisites)
  - [Windows](#windows)
  - [Linux](#linux-ubuntu-2404--debian)
- [Quick Start](#quick-start)
  - [Set up SoftHSM token](#1-set-up-softhsm-token)
  - [Configure .env](#2-configure-env)
  - [Start Docker services](#3-start-docker-services)
  - [Debug the web app](#4-debug-the-web-app)
- [Environment Variables Reference](#environment-variables-reference)
- [SoftHSM Setup Details](#softhsm-setup-details)
- [Running Tests](#running-tests)
- [CI](#ci)
- [Troubleshooting](#troubleshooting)

---

## Architecture (debug view)

```
┌──────────────────────────────────────────────────┐
│  Your machine (VS / dotnet run)                  │
│  ┌──────────────────────┐                        │
│  │  sealforge-web       │──► PostgreSQL (Docker) │
│  │  http://localhost:5290  │   localhost:5432     │
│  └──────────────────────┘                        │
│                                                  │
│  Docker containers:                              │
│  ┌──────────────────────┐                        │
│  │  worker-jsign        │──► PostgreSQL          │
│  │  + PKCS#11 token     │──► artifacts/ volume   │
│  └──────────────────────┘                        │
│  ┌──────────────────────┐                        │
│  │  nginx              │──► web:8080            │
│  │  https://localhost    │                        │
│  └──────────────────────┘                        │
└──────────────────────────────────────────────────┘
```

Web and worker share the same PostgreSQL database. The web enqueues signing jobs;
the worker picks them up, signs via the PKCS#11 token, and stores the result.
Both read/write the same `jobs` table — no HTTP communication between them.

---

## Prerequisites

### Windows

#### Docker Desktop

1. Download from [docker.com](https://www.docker.com/products/docker-desktop/)
2. After install, right-click the Docker whale icon → **Switch to Linux containers** (if it shows "Switch to Windows containers", you're already in Linux mode)
3. Go to **Settings → General** and verify **"Use WSL 2 based engine"** is checked
4. Go to **Settings → Resources → WSL Integration** and enable your Linux distro (e.g. Ubuntu-24.04)
5. Go to **Settings → Resources → Advanced** and allocate at least **4 GB RAM** and **2 CPUs**
6. Apply & Restart

Verify in PowerShell:

```powershell
docker version
docker compose version
```

> If `docker compose` is not found, install Docker Compose plugin from Docker Desktop's Settings → Docker Engine or run:
> ```powershell
> dotnet tool install -g Docker.Compose
> ```

#### Visual Studio

- **Visual Studio 2022** v17.12+ (or VS 2025 Preview) with these workloads:
  - **ASP.NET and web development**
  - **.NET desktop development** (for MSBuild tooling)
- **.NET 10 SDK** — included with VS 2025; for VS 2022 install separately from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0)

Verify in PowerShell:

```powershell
dotnet --version   # Should show 10.0.x
```

#### SoftHSM2

Two options — **WSL2 is strongly recommended**.

**Option A: WSL2 (recommended)**
```bash
# Inside your WSL2 distro:
sudo apt-get update
sudo apt-get install -y softhsm2 opensc openssl
softhsm2-util --version   # Verify
```

**IMPORTANT**: Create the token directory on a **Linux-native filesystem** (e.g. `/home/<user>/sealforge-tokens/`).
Do NOT use `/mnt/c/...` — SoftHSM uses file locking that doesn't work on Windows drives (9p/drvfs).
Docker Desktop with WSL2 backend can access WSL filesystem paths natively.

**Option B: Native Windows (vcpkg)**
```powershell
vcpkg install softhsm2
```
> PKCS#11 interop with native Windows is more fragile. WSL2 is preferred. If you go this route,
> paths in `.env` must use Windows-style paths (e.g. `C:\tools\softhsm2\libsofthsm2.dll`).

#### Line endings (`.gitattributes`)

The repo includes `.gitattributes` that enforces LF endings for `.sh`, `.yml`, `.yaml`, `.env`, and `.md` files.
Clone with default Git settings (autocrlf=true is fine) — the `.gitattributes` rules override your global config.
PowerShell / VS will respect the rules automatically.

```powershell
# Optional: verify after clone
git check-attr eol docs/development.md   # Should show "text" and "eol=lf"
```

### Linux (Ubuntu 24.04 / Debian)

```bash
# Docker Engine + Docker Compose
sudo apt-get install docker.io docker-compose-v2

# .NET 10 SDK
# https://dotnet.microsoft.com/download/dotnet/10.0
# Or via Microsoft's APT feed:
#   https://learn.microsoft.com/dotnet/core/install/linux-ubuntu

# SoftHSM (for local signing without a hardware token)
sudo apt-get install softhsm2 opensc openssl

# Verify
dotnet --version        # 10.0.x
softhsm2-util --version
docker compose version
```

---

## Quick Start

### 1. Set up SoftHSM token

```bash
# Linux / WSL2 — runs the full E2E smoke test script
bash tests/ci/smoke-test-softhsm.sh
```

This creates a token in a temp directory, generates an RSA 2048 key pair, imports
a self-signed code-signing certificate, signs a test EXE with Jsign, and verifies
the signature with osslsigncode. If it passes, SoftHSM is working.

For a persistent token you keep between sessions, use the test fixture directly:

```bash
# Source the setup script output — it prints env vars
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
echo "SOFTHSM2_CONF=$SOFTHSM2_CONF"
echo "TOKEN_LABEL=$TOKEN_LABEL"
echo "TOKEN_PIN=$TOKEN_PIN"
```

Save the PIN to a file the worker will read:

```bash
echo -n "$TOKEN_PIN" > softhsm-pin.txt
chmod 600 softhsm-pin.txt
```

Get the certificate thumbprint (needed for `.env`):

```bash
CERT_DER=$(mktemp)
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login --pin "$TOKEN_PIN" \
    --read-object --type cert --label "sealforge-test-cert" --output-file "$CERT_DER" 2>/dev/null
openssl x509 -inform DER -in "$CERT_DER" -noout -fingerprint -sha1 | cut -d= -f2 | tr -d ':'
rm -f "$CERT_DER"
```

### 2. Configure `.env`

Copy `.env.example` to `.env`:

```bash
cp .env.example .env
```

Edit `.env` with your text editor and set the SoftHSM overrides. The
**`INTERNAL_API_SECRET` is auto-generated** — the one-shot
`sealforge-secret-init` service provisions it (plus the SecretProtector key)
into the `app-secrets` volume on first start; no `.env` entry needed.

```env
# ── PostgreSQL (optional — defaults are fine for local dev) ──
# POSTGRES_USER=postgres
# POSTGRES_PASSWORD=postgres

# ── SoftHSM (local dev without hardware HSM) ────────────────
PKCS11_MODULE=/usr/lib/pkcs11/libsofthsm2.so
WORKER_CERT_THUMBPRINT=85AADC6657F7BE59F4462174EF50AAB4A4AE3F54
WORKER_TIMESTAMP_URL=
SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf

# ── Worker mounts (SoftHSM mode — override defaults) ───────
PKCS11_DIR=/usr/lib/softhsm
TRUST_DIR=./trust
```

> **Legacy PIN file:** the dev override (`docker-compose.dev.yml`) mounts
> `${SECRETS_DIR:-./secrets}/token_pin` at `/run/secrets/token_pin` and sets
> `Worker__AllowLegacyPinSecretFallback=true` — create that file with
> `mkdir -p ./secrets && echo -n "$TOKEN_PIN" > ./secrets/token_pin && chmod 600 ./secrets/token_pin`.
> Without the override the worker uses the encrypted PIN store and the PIN is
> entered in the Admin → Token Review UI instead.

Key overrides explained:

- `INTERNAL_API_SECRET` — **auto-generated** by `sealforge-secret-init` on
  first start. To pin a known value (rotation/automation), see
  [deployment guide](deployment-docker-compose.md#secretprotector-key).
- `PKCS11_MODULE` — points to the SoftHSM module **as mounted inside the
  worker container** (`/usr/lib/pkcs11/` is the fixed mount target of
  `PKCS11_DIR`; `PKCS11_DIR=/usr/lib/softhsm` mounts the host's SoftHSM dir
  there)
- `WORKER_CERT_THUMBPRINT` — SHA-1 fingerprint from the SoftHSM certificate (no colons).
  Optional since TOKENCFG-002: token selection happens in the Admin UI
  (Admin → Tokens); the thumbprint only pins the certificate when set.
- `PIN_FILE` — local path to the PIN text file (worker reads it at startup).
  Requires the `docker-compose.dev.yml` override (`Worker__AllowLegacyPinSecretFallback=true`);
  see the note below.
- `WORKER_TIMESTAMP_URL` — set empty to skip timestamping during local dev (saves time)
- `PKCS11_DIR` — set to `/usr/lib/softhsm` (the host directory containing the `.so`; mounted to `/usr/lib/pkcs11` in the container)
- `TRUST_DIR` — set to `./trust` (local cert trust store, can be empty for SoftHSM)

> **Start command for local dev:** the plaintext PIN file is the **legacy**
> development fallback (PIN-001 replaced it with the browser-encrypted blob in
> production). To use it locally, start with the dev override:
>
> ```bash
> docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d
> ```
>
> `docker-compose.dev.yml` sets `Worker__AllowLegacyPinSecretFallback=true`
> and mounts `./secrets/token_pin`. Without it, the worker uses the encrypted
> PIN store and the PIN is entered in the Admin → Token Review UI instead.

> **Windows note:** If using WSL2 SoftHSM, set `PKCS11_MODULE`, `PKCS11_DIR`, and
> `SOFTHSM2_CONF` to their WSL paths (e.g. `/usr/lib/softhsm/libsofthsm2.so`).
> Docker Desktop with WSL2 backend can access WSL filesystem paths.

#### Fixed `pkcs11/` convention

Keep vendor PKCS#11 modules in the repository's `./pkcs11/` directory. The
Compose worker mount is fixed: `./pkcs11/` on the host becomes
`/usr/lib/pkcs11/` in the worker container. Add this line to `.env`:

```env
PKCS11_DIR=./pkcs11
```

Then copy the `.so` file(s) into that directory and configure the module path
inside the container:

```bash
mkdir -p ./pkcs11
cp /path/to/vendor-module.so ./pkcs11/

# .env
PKCS11_MODULE=/usr/lib/pkcs11/vendor-module.so
# Optional additional modules; comma, semicolon, or newline separated.
PKCS11_EXTRA_LIBS=/usr/lib/pkcs11/another-module.so
```

OpenSC is the default module candidate. The scanner also loads the modules
listed by `PKCS11_EXTRA_LIBS`, deduplicates tokens by serial/label, and keeps
the source library in the Admin → Tokens inventory. A selected token's
`sourceLib` is persisted as `token.source_lib`; deployment environment values
continue to override runtime database selection.

Before starting Docker, verify that every library matches the Docker Engine
architecture and that its native dependencies resolve:

```bash
file ./pkcs11/*.so
ldd ./pkcs11/vendor-module.so
```

For x86_64 Docker use an x86_64 `.so`; for ARM64 Docker use an aarch64/arm64
`.so`. A `.dll` from a Windows host is not usable by the Linux worker image.
`file` identifies architecture mismatches and `ldd` identifies missing vendor
runtime libraries before the worker scan is attempted.

### 3. Start Docker services

```bash
# Start PostgreSQL + web + worker (all four)
docker compose up -d

# Or start only PostgreSQL + worker (debug web separately)
docker compose up -d postgres sealforge-worker-jsign

# Check everything is healthy
docker compose ps
docker compose logs sealforge-worker-jsign | tail -20
```

The worker runs by default in the base stack (only the physical-USB `pcscd`
sidecar is profile-gated). If you omit the USB override, no `--profile` flag
is needed — the worker starts together with web and postgres.

Verify the worker found the token:

```bash
docker compose logs sealforge-worker-jsign | grep -i "pkcs11\|token\|thumbprint"
```

You should see lines about loading the PKCS#11 module successfully. If you see
errors about your PKCS#11 module not found, check that `.env` is being read —
`docker compose` reads `.env` from the project directory by default.

### 4. Debug the web app

#### Windows (Visual Studio) — Full Step-by-Step

This guide walks you through debugging the SealForge web app from Visual Studio
while PostgreSQL and the signing worker run in Docker containers.

---

##### 1. Set up SoftHSM (WSL2)

Open your WSL2 terminal and create a token on a **Linux-native** filesystem:

```bash
# Create token directory (NOT under /mnt/c/ — file locking doesn't work there)
export TOKEN_DIR=/home/$(whoami)/sealforge-tokens
export TOKEN_LABEL="SealForgeTest"
export TOKEN_PIN="12345678"

mkdir -p "$TOKEN_DIR"

# SoftHSM config
cat > "$TOKEN_DIR/softhsm2.conf" <<EOF
directories.tokendir = $TOKEN_DIR
objectstore.backend = file
log.level = ERROR
EOF
export SOFTHSM2_CONF="$TOKEN_DIR/softhsm2.conf"

# Initialize token
softhsm2-util --init-token --free --label "$TOKEN_LABEL" \
    --so-pin "$TOKEN_PIN" --pin "$TOKEN_PIN"

# Generate RSA key
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 \
    -out "$TOKEN_DIR/test-key.pem"

# Create self-signed certificate
openssl req -new -x509 -key "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-cert.pem" -days 3650 \
    -subj "/CN=SealForge Test Signing/O=SealForge Test/OU=Development"

# Convert to PKCS#8 for softhsm2-util
openssl pkcs8 -topk8 -nocrypt -in "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-key-pkcs8.pem"

# Import key to token
softhsm2-util --import "$TOKEN_DIR/test-key-pkcs8.pem" \
    --token "$TOKEN_LABEL" --label "sealforge-test-key" \
    --id A1B2 --pin "$TOKEN_PIN"

# Import certificate to token
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --write-object "$TOKEN_DIR/test-cert.pem" \
    --type cert --label "sealforge-test-cert" --id A1B2

# Verify
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --list-objects
```

Save the PIN to a file and get the certificate thumbprint:

```bash
# Save PIN
echo -n "$TOKEN_PIN" > "$TOKEN_DIR/softhsm-pin.txt"
chmod 600 "$TOKEN_DIR/softhsm-pin.txt"

# Get SHA-1 thumbprint (no colons, uppercase)
openssl x509 -in "$TOKEN_DIR/test-cert.pem" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
# Example output: 85AADC6657F7BE59F4462174EF50AAB4A4AE3F54

# Cleanup key material
rm -f "$TOKEN_DIR/test-key.pem" "$TOKEN_DIR/test-key-pkcs8.pem"
```

Keep the thumbprint — you'll need it in the `.env` file.

---

##### 2. Configure `.env` for Windows + WSL2

From the project root (on Windows), copy the example:

```powershell
copy .env.example .env
```

Edit `.env` with Notepad or VS Code and set the SoftHSM overrides. The paths
refer to the WSL2 filesystem — Docker Desktop's WSL2 backend can reach them.

```env
# ── PostgreSQL (defaults are fine for local dev) ──
# POSTGRES_USER=postgres
# POSTGRES_PASSWORD=postgres

# ── SoftHSM (local dev without hardware HSM) ────────
PKCS11_MODULE=/usr/lib/softhsm/libsofthsm2.so
WORKER_CERT_THUMBPRINT=85AADC6657F7BE59F4462174EF50AAB4A4AE3F54
PIN_FILE=/home/<your-username>/sealforge-tokens/softhsm-pin.txt
WORKER_TIMESTAMP_URL=
SOFTHSM2_CONF=/home/<your-username>/sealforge-tokens/softhsm2.conf

# ── Required — Web↔worker internal API secret ───────
INTERNAL_API_SECRET=dev-internal-api-secret

# ── Worker mounts (SoftHSM mode) ────────────────────
SECRETS_DIR=.                          # token_pin mounted from ./secrets, but PIN_FILE points to WSL path
PKCS11_DIR=/usr/lib/softhsm
TRUST_DIR=./trust
```

> Replace `<your-username>` with your WSL2 username (run `whoami` in WSL2).
> The `SECRETS_DIR=./secrets` default will be overridden for the PIN file by
> the explicit `PIN_FILE` path above — Docker Compose maps the env-var paths,
> not the compose-file defaults.

---

##### 3. Start Docker services

Open PowerShell (or your WSL2 terminal) at the project root:

```powershell
# Start PostgreSQL + signing worker (web will run from VS)
docker compose up -d postgres sealforge-worker-jsign

# Wait a few seconds, then verify
docker compose ps

# Check worker logs for SoftHSM token initialization
docker compose logs sealforge-worker-jsign --tail 30
```

You should see the worker finding the SoftHSM token. Look for lines matching
`pkcs11`, `token`, or `thumbprint`. If you see PKCS#11 module errors, double-check
your `.env` — the compose file reads it automatically from the project root.

---

##### 4. Open the solution in Visual Studio

1. Launch **Visual Studio 2022** (v17.12+) or **VS 2025 Preview**
2. **File → Open → Project/Solution** → navigate to `SealForge.sln` in the repo root
3. Wait for Solution Explorer to load. The solution has these projects:

   ```
   src\
     SealForge.Domain          — Domain layer (entities, enums)
     SealForge.Application     — Application logic (services, DTOs)
     SealForge.Infrastructure  — Persistence, PKCS#11, signing infrastructure
     SealForge.Web             — Blazor Server UI + REST API  ← debug this
     SealForge.Worker.Jsign    — Background signing worker
   tests\
     SealForge.Tests           — Unit & integration tests
   ```

---

##### 5. Set the startup project

In **Solution Explorer**:

1. Right-click **`SealForge.Web`** → **Set as Startup Project** (name becomes bold)
2. In the VS toolbar, find the green **Run** button dropdown — select **`https`**

   The dropdown shows the launch profiles defined in
   `src/SealForge.Web/Properties/launchSettings.json`:
   - `http`  → `http://localhost:5290`
   - `https` → `https://localhost:7291;http://localhost:5290`

---

##### 6. Configure the database connection string

The locally-running web app needs to reach PostgreSQL in Docker. Open
`src/SealForge.Web/Properties/launchSettings.json` and add the connection string
to the **`https`** profile's `environmentVariables`:

```json
"https": {
  "commandName": "Project",
  "dotnetRunMessages": true,
  "launchBrowser": true,
  "applicationUrl": "https://localhost:7291;http://localhost:5290",
  "environmentVariables": {
    "ASPNETCORE_ENVIRONMENT": "Development",
    "ConnectionStrings__SealForgeDb": "Host=localhost;Database=sealforge;Username=postgres;Password=postgres"
  }
}
```

> **Why this works:** Docker Desktop (WSL2 mode) exposes container ports on
> `localhost` of the Windows host. The PostgreSQL container listens on port
> 5432 (no explicit `ports:` mapping in `docker-compose.yml`, but Docker Desktop's
> host networking makes it reachable). The connection string `Host=localhost;...`
> therefore connects from the Windows-hosted VS debugger to the Docker-hosted
> PostgreSQL seamlessly.

**Alternative — system environment variable (persistent):**
```powershell
# Run once in PowerShell (per-user scope — survives VS restarts)
[Environment]::SetEnvironmentVariable(
    "ConnectionStrings__SealForgeDb",
    "Host=localhost;Database=sealforge;Username=postgres;Password=postgres",
    "User"
)
```
Restart Visual Studio after setting.

---

##### 7. Press F5 and debug

1. Ensure Docker services are still running: `docker compose ps`
2. In Visual Studio, select the **`https`** profile from the toolbar dropdown
3. Press **F5** (or **Debug → Start Debugging**)
4. Visual Studio builds the solution, launches the Kestrel web server at
   `https://localhost:7291`, and opens a browser
5. You should see the SealForge login page

**What happens behind the scenes:**

| Component | Where it runs | How to reach it |
|-----------|--------------|-----------------|
| **sealforge-web** | Visual Studio (your Windows desktop) | Browser at `https://localhost:7291` |
| **PostgreSQL** 16 | Docker container (`sealforge-postgres`) | `localhost:5432` (from Windows) |
| **sealforge-worker-jsign** | Docker container | Picks up signing jobs from DB |
| **nginx** | Docker container | `https://localhost` (port 443) |

The web app connects to PostgreSQL directly via `localhost:5432`. The worker
reads the same DB from inside Docker (via the `postgres` Docker network hostname).
When you sign a document through the web UI:
1. Web app inserts a signing job into the `jobs` table
2. Worker picks it up, signs via SoftHSM, writes the result to the `artifacts`
   volume
3. Web app reads the signed artifact status from the DB

---

##### 8. Debugging the worker (advanced)

The signing worker normally runs in Docker. Most developers only need to debug
the web app from Visual Studio — the worker handles signing in the background.

**Option A: Worker in Docker (recommended for most work)**

```powershell
# Worker already running from step 3
docker compose logs sealforge-worker-jsign --tail 20 --follow
```
Use `--follow` to watch signing jobs being processed in real time.

**Option B: Worker from Visual Studio (need to step through signing code)**

1. Install SoftHSM on WSL2 (already done in step 1)
2. Right-click **`SealForge.Worker.Jsign`** → **Set as Startup Project**
3. Edit `src/SealForge.Worker.Jsign/Properties/launchSettings.json`:

   ```json
   {
     "profiles": {
       "SealForge.Worker.Jsign": {
         "commandName": "Project",
         "dotnetRunMessages": true,
         "environmentVariables": {
           "DOTNET_ENVIRONMENT": "Development",
           "ConnectionStrings__SealForgeDb": "Host=localhost;Database=sealforge;Username=postgres;Password=postgres",
           "Worker__Pkcs11ModulePath": "/usr/lib/softhsm/libsofthsm2.so",
           "Worker__CertificateThumbprint": "85AADC6657F7BE59F4462174EF50AAB4A4AE3F54",
           "Worker__PinSecretFilePath": "C:\\Users\\<you>\\sealforge-tokens\\softhsm-pin.txt",
           "Worker__AllowLegacyPinSecretFallback": "true",
           "Worker__InternalApiSecret": "dev-internal-api-secret",
           "Worker__TimestampUrl": "",
           "Worker__ArtifactStoragePath": "C:\\tmp\\sealforge-artifacts"
         }
       }
     }
   }
   ```

   > **⚠️ Path note:** When running the worker natively on Windows (not in Docker),
   > the SoftHSM module path and PIN file must be Windows-accessible.
   > Copy the WSL2 `softhsm-pin.txt` to a Windows path or use a network share
   > (`\\wsl.localhost\Ubuntu\home\<user>\sealforge-tokens\softhsm-pin.txt`).
   > The PKCS#11 module path must point to a Windows SoftHSM DLL (vcpkg install).

4. Press **F5** — the worker starts and connects to Docker-hosted PostgreSQL

**Option C: Multiple startup projects (VS)**

Debug both web and worker simultaneously:

1. Right-click the solution in Solution Explorer → **Set Startup Projects**
2. Select **Multiple startup projects**
3. Set both `SealForge.Web` and `SealForge.Worker.Jsign` to **Start**
4. Click OK
5. Press **F5** — both projects start in the same debug session
6. Use the **Processes** window (Debug → Windows → Processes) to switch between them

> Worker debugging natively on Windows with SoftHSM is complex. The WSL2 token
> directory is on a Linux filesystem, and the native Windows .NET runtime can't
> load `libsofthsm2.so` directly. For most scenarios, **Option A (worker in Docker)**
> is sufficient — watch the logs to verify signing works. Only go through
> Option B/C if you need to step through `SealForge.Worker.Jsign` code.

---

#### Linux

```bash
# Set the connection string so the locally-running web app
# can reach Docker-hosted PostgreSQL:
export ConnectionStrings__SealForgeDb="Host=localhost;Database=sealforge;Username=postgres;Password=postgres"

cd src/SealForge.Web
dotnet run
# → http://localhost:5290
# → https://localhost:7291
```

The `ConnectionStrings__SealForgeDb` env var overrides `appsettings.json`. The
default in `Program.cs` is `Host=localhost;...` which works out of the box when
PostgreSQL is in Docker with port 5432 exposed (it is — Docker Compose uses
the default bridge network).

**VS Code debugging:**

1. Open the project root in VS Code
2. Install the C# Dev Kit extension
3. Open `src/SealForge.Web/Program.cs`
4. Press **F5** (or Run → Start Debugging)
5. Choose "C#" environment when prompted
6. Select `SealForge.Web` as the launch project

If `launch.json` doesn't exist, create `.vscode/launch.json`:

```json
{
    "version": "0.2.0",
    "configurations": [
        {
            "name": "SealForge.Web",
            "type": "dotnet",
            "request": "launch",
            "projectPath": "${workspaceFolder}/src/SealForge.Web/SealForge.Web.csproj",
            "env": {
                "ConnectionStrings__SealForgeDb": "Host=localhost;Database=sealforge;Username=postgres;Password=postgres",
                "ASPNETCORE_ENVIRONMENT": "Development"
            }
        }
    ]
}
```

**CLI debugging with `dotnet watch`:**

```bash
cd src/SealForge.Web
dotnet watch run
# Hot reload on code changes — no restart needed
```

---

## Environment Variables Reference

All Docker Compose defaults can be overridden in `.env`. The `.env` file is
`gitignore`d — your settings stay local.

Unless noted, all variables listed below are **optional** — defaults exist
for local development and minimal deployment.

---

### A. `.env` — Docker Compose Shorthand Variables

These are the short names you set in `.env`. Docker Compose reads them
directly and injects them into containers as the corresponding long config
keys (see §B).

#### Database

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `POSTGRES_USER` | No | `postgres` | PostgreSQL superuser name |
| `POSTGRES_PASSWORD` | No | `postgres` | PostgreSQL superuser password |

#### Internal API (Web ↔ Worker)

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `INTERNAL_API_SECRET` | No (auto-generated) | *(provisioned by `sealforge-secret-init`)* | Shared secret authenticating Web→worker internal API calls. Generated automatically into the `app-secrets` volume on first start; read via `AddKeyPerFile`. Pin a known value only for rotation/automation (see deployment guide) |

#### Worker — PKCS#11 / Signing

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `PKCS11_MODULE` | No | _(none — user supplies)_ | Path to your PKCS#11 shared library (SoftHSM: `/usr/lib/softhsm/libsofthsm2.so`; any vendor module you supply). Empty → health reports "module not configured" |
| `PKCS11_EXTRA_LIBS` | No | _(empty)_ | Additional container-side PKCS#11 libraries, separated by comma, semicolon, or newline; scanned with the OpenSC default |
| `WORKER_CERT_THUMBPRINT` | No (since TOKENCFG-002) | *(empty)* | SHA-1 certificate thumbprint (uppercase hex, no colons). Optional — token selection happens in the Admin UI; when set, pins the certificate |
| `WORKER_CERT_LABEL` | No | *(empty)* | Optional PKCS#11 `CKA_LABEL` passed to Jsign as `--alias` |
| `PKCS11_SLOT` | No | *(empty)* | Optional slot ID; worker auto-detects the first token-present slot when empty |
| `PKCS11_CONFIG` | No | *(empty)* | Optional deployer-provided SunPKCS11 config file; worker generates one from module/slot when unset |
| `PIN_FILE` | No | `/run/secrets/token_pin` | **Legacy dev only** — path to plaintext PIN file (requires `docker-compose.dev.yml` / `Worker__AllowLegacyPinSecretFallback=true`). Production uses the browser-encrypted blob (PIN-001) |
| `WORKER_TIMESTAMP_URL` | No | `http://timestamp.digicert.com` | RFC 3161 TSA URL. Set empty to skip timestamping |

#### Worker — Host Mount Directories

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SECRETS_DIR` | No | `./secrets` | Host directory → mounted to `/run/secrets` (must contain `token_pin`) |
| `PKCS11_DIR` | No | `./pkcs11` | Host directory with HSM drivers → mounted to `/usr/lib/pkcs11` |
| `TRUST_DIR` | No | `./trust` | Host directory with CA certs → mounted to `/etc/ssl/certs/sealforge` |

#### Nginx / TLS

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SEALFORGE_TLS_MODE` | No | `external` | TLS mode: `external` (bring your own cert) or `local-self-signed` |
| `SEALFORGE_PUBLIC_URL` | No | `https://sealforge.example.com` | Public-facing URL (used for SAN validation and generated links) |
| `SEALFORGE_TLS_CERT_FILE` | No | `/etc/nginx/certs/fullchain.pem` | TLS certificate file path (container path) |
| `SEALFORGE_TLS_KEY_FILE` | No | `/etc/nginx/certs/key.pem` | TLS private key file path (container path) |
| `SEALFORGE_MAX_UPLOAD_SIZE` | No | `1024` | Max upload size in MiB. Nginx computes `client_max_body_size = this + 5`. Hard cap: `4096` |

#### Docker Image Tag

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SEALFORGE_IMAGE_TAG` | No | `v1.0.0-beta.3` | Image tag used by `docker-compose.prod.yml`. Format: `web-{tag}`, `worker-jsign-{tag}`, `nginx-{tag}` |

#### SoftHSM (local development)

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SOFTHSM2_CONF` | No | — | Path to SoftHSM2 configuration file. Used by tests and local worker (not in compose by default) |

---

### B. .NET Configuration Keys (kebab or `__` double-underscore)

These are the long config keys that the .NET code reads. Docker Compose
injects most of them automatically from the `A` shorthand above.

#### Web App (`SealForge.Web`)

| Configuration key | .env / env var | Default | Required | Description |
|---|---|---|---|---|
| `ConnectionStrings:SealForgeDb` / `ConnectionStrings__SealForgeDb` | `ConnectionStrings__SealForgeDb` | `Host=localhost;...` | Yes | PostgreSQL connection string |
| `SEALFORGE_MAX_UPLOAD_SIZE` | `SEALFORGE_MAX_UPLOAD_SIZE` | `1024m` | No | Max request body size. Suffix: `m` (MiB) or `g` (GiB). Invalid / over-cap (`4096m`) → container exits on startup |
| `HealthChecks:ArtifactStoragePath` / `HealthChecks__ArtifactStoragePath` | — | `<cwd>/artifacts` | No | Artifact storage path for health checks |
| `HealthChecks:PgDataPath` / `HealthChecks__PgDataPath` | — | _(none)_ | No | PostgreSQL data directory path for disk health check; omitted when not set |
| `HealthChecks:DiskDegradedUsageThreshold` / `HealthChecks__DiskDegradedUsageThreshold` | — | `0.90` | No | Disk usage fraction that triggers degraded health status |
| `PostgreSqlBackupRestore:PgDumpPath` / `PostgreSqlBackupRestore__PgDumpPath` | — | `pg_dump` | No | Path to pg_dump executable |
| `PostgreSqlBackupRestore:PgRestorePath` / `PostgreSqlBackupRestore__PgRestorePath` | — | `pg_restore` | No | Path to pg_restore executable |
| `PostgreSqlBackupRestore:CommandTimeoutSeconds` / `PostgreSqlBackupRestore__CommandTimeoutSeconds` | — | `1800` | No | Command timeout for backup/restore operations (seconds) |
| `PostgreSqlBackupRestore:TemporaryDirectory` / `PostgreSqlBackupRestore__TemporaryDirectory` | — | `<temp>/sealforge-backups` | No | Temporary directory for backup artifacts |
| `PostgreSqlBackupRestore:MaxRestoreBytes` / `PostgreSqlBackupRestore__MaxRestoreBytes` | — | `4294967296` (4 GiB) | No | Maximum bytes accepted for a restore |
| `SecretProtector:KeyFilePath` / `SecretProtector__KeyFilePath` | — | `/run/sealforge-secrets/sealforge_protector_key` | No | Path to the exactly 32-byte SecretProtector key file (auto-provisioned by `sealforge-secret-init`) |
| `SecretProtector:FailOnMissingKey` / `SecretProtector__FailOnMissingKey` | — | `true` outside Development/Testing | No | Fail startup when the key file is missing |
| `SecretProtector:AllowDevelopmentFallback` / `SecretProtector__AllowDevelopmentFallback` | — | `true` only in Development/Testing/IntegrationTest | No | Explicitly permits the deterministic fallback only in approved non-production environments |

#### Worker (`SealForge.Worker.Jsign`)

| Configuration key | .env / env var | Default | Required | Description |
|---|---|---|---|---|
| `ConnectionStrings:SealForgeDb` / `ConnectionStrings__SealForgeDb` | `ConnectionStrings__SealForgeDb` | — (worker has no fallback — compose sets it) | **Yes** | PostgreSQL connection string |
| `Worker:Pkcs11ModulePath` / `Worker__Pkcs11ModulePath` | `PKCS11_MODULE` | — (empty → "module not configured") | No | PKCS#11 module path |
| `Worker:CertificateThumbprint` / `Worker__CertificateThumbprint` | `WORKER_CERT_THUMBPRINT` | — | No | SHA-1 certificate thumbprint; optional since TOKENCFG-002 (UI token selection) |
| `Worker:CertificateLabel` / `Worker__CertificateLabel` | `WORKER_CERT_LABEL` | — | No | PKCS#11 `CKA_LABEL` used as Jsign `--alias` |
| `Worker:Pkcs11Slot` / `Worker__Pkcs11Slot` | `PKCS11_SLOT` | — | No | Slot ID; auto-detected when empty |
| `Worker:Pkcs11ConfigPath` / `Worker__Pkcs11ConfigPath` | `PKCS11_CONFIG` | — | No | Optional SunPKCS11 config; generated when unset |
| `Worker:PinSecretFilePath` / `Worker__PinSecretFilePath` | `PIN_FILE` | `/run/secrets/token_pin` | No | **Legacy dev only** — plaintext PIN file path (needs `docker-compose.dev.yml`) |
| `Worker:AllowLegacyPinSecretFallback` / `Worker__AllowLegacyPinSecretFallback` | — (dev.yml) | `false` | No | Enables the legacy plaintext PIN-file fallback; production keeps the encrypted PIN store |
| `Worker:InternalApiSecret` / `Worker__InternalApiSecret` | — (auto-provisioned) | *(generated by `sealforge-secret-init` into `app-secrets`)* | No | Shared secret for the internal status/PIN API; auto-generated into the shared `app-secrets` volume (`/run/sealforge-secrets`), read via `AddKeyPerFile`. Worker middleware returns 401 on mismatch |
| `Worker:TimestampUrl` / `Worker__TimestampUrl` | `WORKER_TIMESTAMP_URL` | `http://timestamp.digicert.com` | No | RFC 3161 timestamp authority URL |
| `Worker:VerificationTrustStorePath` / `Worker__VerificationTrustStorePath` | — | `/etc/ssl/certs/ca-certificates.crt` | No | Rebuilt OS CA bundle used by Authenticode and NuGet verification |
| `Worker:ArtifactStoragePath` / `Worker__ArtifactStoragePath` | — | `/var/lib/sealforge/artifacts` | No | Signed artifact storage path |
| `Worker:SecretsDirectory` / `Worker__SecretsDirectory` | — | `/run/secrets` | No | Directory where the secret provider looks for PIN files |

#### ASP.NET Core built-in

| Configuration key | .env / env var | Default | Required | Description |
|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Production` | No | Environment name. Set to `Development` for detailed error pages |
| `ASPNETCORE_URLS` | `ASPNETCORE_URLS` | `http://+:8080` (compose) | No | URL the web host binds to |
| `DOTNET_ENVIRONMENT` | `DOTNET_ENVIRONMENT` | — | No | Worker environment name (default: `Production` via host builder) |

---

### C. Nginx Entrypoint — Internal / Derived Variables

These are computed or exported **inside** the Nginx container at startup.
You do **not** set them in `.env` — they are derived from the `A` variables
above, or extracted from the TLS certificate.

| Variable | Source | Example value | Description |
|---|---|---|---|
| `SEALFORGE_SERVER_NAME` | Derived from `SEALFORGE_PUBLIC_URL` | `sealforge.example.com` | Host extracted from the public URL |
| `SEALFORGE_CLIENT_MAX_BODY_SIZE` | Derived from `SEALFORGE_MAX_UPLOAD_SIZE + 5` | `1029m` | Nginx `client_max_body_size` |
| `SEALFORGE_TLS_FINGERPRINT_SHA256` | Extracted from cert | `a1b2c3...` | SHA-256 fingerprint of the DER certificate |
| `SEALFORGE_TLS_SUBJECT` | Extracted from cert | `/CN=sealforge.example.com` | Certificate subject DN |
| `SEALFORGE_TLS_ISSUER` | Extracted from cert | `/CN=MyCA` | Certificate issuer DN |
| `SEALFORGE_TLS_NOT_BEFORE` | Extracted from cert | `Jan 1 00:00:00 2026 GMT` | Certificate validity start |
| `SEALFORGE_TLS_NOT_AFTER` | Extracted from cert | `Jan 1 00:00:00 2027 GMT` | Certificate validity end |
| `SEALFORGE_TLS_SAN_MATCHES` | Computed | `true` / `false` | Whether SAN contains `DNS:<PUBLIC_URL_HOST>` |
| `SEALFORGE_TLS_SELF_SIGNED` | Computed | `true` / `false` | Whether issuer equals subject (self-signed detection) |
| `SEALFORGE_TLS_MODE` | Passed through from compose | `external` | Mirror of the compose variable |

These are injected as proxy headers (`X-SealForge-Tls-*`) and consumed by
`TlsCertificateMetadataService` in the web app for health dashboard display
and certificate-change detection.

---

### D. Internal Runtime Variables (not user-configurable)

These are set by the application at runtime, never by the user.

| Variable | Set by | Description |
|---|---|---|
| `PGPASSWORD` | `PostgreSqlBackupRestoreService` / `InitialSetupRestoreService` | PostgreSQL password for `pg_dump`/`pg_restore` subprocesses. Never exposed to process arguments |

---

### E. Docker Compose Built-in Variable

| Variable | Required | Description |
|---|---|---|
| `COMPOSE_PROFILES` | No | Docker Compose profiles. Only the physical-USB `usb` profile is gated — the worker runs by default. Set `COMPOSE_PROFILES=usb` or use `-f docker-compose.usb.yml` to activate the pcscd sidecar |

---

### F. Test-Only Environment Variables

These are read by the `SoftHsmSigningTool` test helper. They allow CI and
local test runners to override defaults without modifying source.

| Variable | Default | Description |
|---|---|---|
| `WORKER_PKCS11_MODULE_PATH` | `/usr/lib/softhsm/libsofthsm2.so` | PKCS#11 module path for SoftHSM tests |
| `WORKER_CERT_THUMBPRINT` | `85AADC6657F7BE59F4462174EF50AAB4A4AE3F54` | Certificate thumbprint for SoftHSM test token |
| `WORKER_TOKEN_PIN` | `1234` | Token PIN for SoftHSM test token |
| `SOFTHSM2_CONF` | *(none)* | SoftHSM2 configuration file path. Required for test infrastructure; checked by `SoftHsmSigningTool.IsAvailable()` |

---

### G. CI/CD Secrets (GitHub Actions)

These are stored as GitHub repository secrets, not `.env` variables.

| Secret | Used by | Description |
|---|---|---|
| `DOCKERHUB_USERNAME` | `docker-hub-publish.yml` | Docker Hub username (e.g. `semihkiroglu`) |
| `DOCKERHUB_TOKEN` | `docker-hub-publish.yml` | Docker Hub access token (classic PAT or fine-grained) |

---

## SoftHSM Setup Details

SoftHSM emulates a PKCS#11 hardware security module in software. It is used
in development and CI for testing the code-signing pipeline without a physical
HSM token.

### Overview

The test infrastructure includes two entry points:

| Script | Purpose |
|--------|---------|
| `tests/ci/smoke-test-softhsm.sh` | **Fully standalone** E2E smoke test — inlines all token setup, creates a test .NET EXE/DLL, signs with Jsign, and verifies with osslsigncode. CI uses this. |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | Lightweight setup — creates token and outputs env vars for sourcing. Used by xUnit test fixtures. |

Both are **idempotent** — safe to run multiple times. If the token already
exists, setup is skipped.

### Prerequisites

```bash
# Ubuntu / Debian
sudo apt-get install softhsm2 opensc openssl osslsigncode

# Verify
softhsm2-util --version
pkcs11-tool --version
openssl version
```

For signing: [Jsign JAR](https://github.com/ebourg/jsign/releases) at `/opt/jsign.jar`
(or set `JSIGN_JAR` env var).

**Java 11+** is required for Jsign.

### Quick start (standalone smoke test)

```bash
# From repo root — this tests the full sign+verify pipeline
bash tests/ci/smoke-test-softhsm.sh
```

### Step-by-step manual setup (Linux)

These steps create a persistent SoftHSM token that survives the current shell.

```bash
# ── 1. Set up directories ──
export TOKEN_DIR=/tmp/sealforge-softhsm-tokens
export TOKEN_LABEL="SealForgeTest"
export TOKEN_PIN="12345678"
export CERT_ID="A1B2"
export CERT_SUBJECT="/CN=SealForge Test Signing/O=SealForge Test/OU=Development"

mkdir -p "$TOKEN_DIR"

# ── 2. Create SoftHSM configuration ──
# This tells SoftHSM where to store token data on disk
cat > "$TOKEN_DIR/softhsm2.conf" <<EOF
directories.tokendir = $TOKEN_DIR
objectstore.backend = file
log.level = ERROR
EOF
export SOFTHSM2_CONF="$TOKEN_DIR/softhsm2.conf"

# ── 3. Initialize a SoftHSM slot (token) ──
# --free     use the first available slot
# --label    friendly name for the token
# --so-pin   Security Officer PIN (used for token administration)
# --pin      User PIN (used for signing operations)
softhsm2-util --init-token --free --label "$TOKEN_LABEL" \
    --so-pin "$TOKEN_PIN" --pin "$TOKEN_PIN"

# ── 4. Generate an RSA 2048-bit private key ──
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 \
    -out "$TOKEN_DIR/test-key.pem"

# ── 5. Create a self-signed X.509 certificate (10 years) ──
openssl req -new -x509 -key "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-cert.pem" -days 3650 \
    -subj "$CERT_SUBJECT"

# ── 6. Convert key to PKCS#8 format ──
# softhsm2-util --import requires PKCS#8 DER/PEM, not legacy PKCS#1
openssl pkcs8 -topk8 -nocrypt -in "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-key-pkcs8.pem"

# ── 7. Import the private key into the SoftHSM token ──
softhsm2-util --import "$TOKEN_DIR/test-key-pkcs8.pem" \
    --token "$TOKEN_LABEL" --label "sealforge-test-key" \
    --id "$CERT_ID" --pin "$TOKEN_PIN"

# ── 8. Import the certificate into the SoftHSM token ──
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --write-object "$TOKEN_DIR/test-cert.pem" \
    --type cert --label "sealforge-test-cert" --id "$CERT_ID"

# ── 9. Verify objects on the token ──
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --list-objects

# Expected output:
#   Public Key Object; RSA 2048 bits
#   label:      sealforge-test-key
#   ID:         a1b2
#   Certificate Object; type = X.509 cert
#   label:      sealforge-test-cert
#   ID:         a1b2

# ── 10. Get the certificate SHA-1 thumbprint ──
# Used in .env as WORKER_CERT_THUMBPRINT (no colons, uppercase)
openssl x509 -in "$TOKEN_DIR/test-cert.pem" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
# Example output: 85AADC6657F7BE59F4462174EF50AAB4A4AE3F54

# ── 11. Save the PIN to a file ──
# The worker reads the PIN from this file at startup
echo -n "$TOKEN_PIN" > softhsm-pin.txt
chmod 600 softhsm-pin.txt

# ── 12. Cleanup key material ──
# Token has the key and cert now — scratch files are no longer needed
rm -f "$TOKEN_DIR/test-key.pem" "$TOKEN_DIR/test-key-pkcs8.pem"
```

### Manual setup (Windows)

SoftHSM on Windows has two options. **WSL2 is strongly recommended.**

#### Option A: WSL2 (recommended)

Run **all** of the Linux steps above inside your WSL2 distro
(Ubuntu 24.04 LTS works well).

```bash
# Inside WSL2 terminal (not PowerShell)

# Install packages
sudo apt-get update && sudo apt-get install -y softhsm2 opensc openssl

# Create a persistent token directory on Linux filesystem
# IMPORTANT: Do NOT use /mnt/c/... — SoftHSM file locking won't work on
# Windows drives (9p/drvfs).
export TOKEN_DIR=~/sealforge-softhsm-tokens
mkdir -p "$TOKEN_DIR"

# Then follow steps 2-12 from the Linux section above
```

**Using the token from Docker Desktop:**
Docker Desktop with WSL2 backend can reach WSL2 filesystem paths. In `.env`:

```env
PKCS11_MODULE=/usr/lib/softhsm/libsofthsm2.so
PKCS11_DIR=/usr/lib/softhsm
SOFTHSM2_CONF=/home/<user>/sealforge-softhsm-tokens/softhsm2.conf
```

#### Option B: Native Windows via vcpkg

```powershell
# Install vcpkg if not already installed
git clone https://github.com/Microsoft/vcpkg.git
.\vcpkg\bootstrap-vcpkg.bat

# Install SoftHSM2
.\vcpkg\install softhsm2

# The DLL is at: .\vcpkg\packages\softhsm2_x64-windows\bin\softhsm2.dll
```

**Caveats for native Windows SoftHSM:**
- The PKCS#11 module path ends in `.dll`, not `.so`
- File paths need Windows-style or forward-slash notation
- Jsign's PKCS#11 interop with native Windows is less tested
- The worker in Docker Desktop cannot access native Windows SoftHSM
  (only WSL2 or Linux containers can)
- WSL2 is preferred for all development scenarios

### Persistent token for development

For a token that stays between sessions (unlike `mktemp`-based smoke tests):

```bash
# Use setup.sh directly — it is idempotent
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
echo "SOFTHSM2_CONF=$SOFTHSM2_CONF"
echo "TOKEN_LABEL=$TOKEN_LABEL"
echo "TOKEN_PIN=$TOKEN_PIN"
```

### Key and certificate details

| Property | Value |
|----------|-------|
| Token label | `SealForgeTest` |
| SO PIN | `12345678` (same as user PIN for dev) |
| User PIN | `12345678` |
| Key label | `sealforge-test-key` |
| Key type | RSA 2048-bit |
| Key ID | `A1B2` (lowercase hex in some tools) |
| Cert label | `sealforge-test-cert` |
| Cert type | Self-signed X.509 v3 |
| Cert validity | 10 years (3650 days) |
| Subject | `/CN=SealForge Test Signing/O=SealForge Test/OU=Development` |

### Jsign signing with SoftHSM

Once the token is initialized:

```bash
# Create a PKCS#11 config file for Jsign
cat > pkcs11.cfg <<EOF
name = SoftHSM
library = /usr/lib/softhsm/libsofthsm2.so
slot = 0
EOF

# Sign a file
java -jar /opt/jsign.jar \
    --keystore pkcs11.cfg \
    --storetype PKCS11 \
    --alias sealforge-test-cert \
    --storepass file:softhsm-pin.txt \
    --tsaurl "http://timestamp.digicert.com" \
    myfile.exe

# Verify
osslsigncode verify -CAfile my-cert.pem myfile.exe
```

---

## Running Tests

```bash
# All tests (from repo root)
dotnet test

# Specific test project
dotnet test tests/SealForge.Tests

# With filter
dotnet test --filter "FullyQualifiedName~SigningService"

# Verbose output for debugging failures
dotnet test -v detailed
```

Tests use **Testcontainers** for PostgreSQL — no Docker Compose needed for the
database. Testcontainers spins up a fresh `postgres:16-alpine` container per
test run.

SoftHSM-based integration tests require `softhsm2` installed on the host.
The test fixture at `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh`
creates an isolated token per test class.

---

## CI

The CI pipeline (`.github/workflows/test.yml`) installs SoftHSM and configures
the token directly on the GitHub Actions runner:

```bash
sudo apt-get install -y softhsm2 opensc openssl osslsigncode
bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh)"
dotnet test
```

It does **not** use Docker Compose — tests are self-contained via Testcontainers.

The smoke test (`tests/ci/smoke-test-softhsm.sh`) is also run in CI as a
separate gate to validate the full sign+verify pipeline.

---

## Troubleshooting

### "Docker Desktop not running" (Windows)

```
error during connect: Get "...": open //./pipe/docker_engine: The system cannot find the file specified.
```

→ Start Docker Desktop from the Start Menu. Wait for the whale icon to stop
animating in the system tray.

### "PKCS#11 module: cannot open shared object file" (worker)

The worker is looking for the production HSM driver. Set `.env`:

```env
PKCS11_MODULE=/usr/lib/softhsm/libsofthsm2.so
PKCS11_DIR=/usr/lib/softhsm
```

Then restart: `docker compose down && docker compose up -d`

### "No slot with a token was found" (SoftHSM)

SoftHSM config not found. The worker runs inside Docker — it needs
`SOFTHSM2_CONF` mounted or set. Check:

```bash
# Does the token directory exist?
ls /tmp/sealforge-softhsm-tokens/

# Is SOFTHSM2_CONF set?
echo $SOFTHSM2_CONF

# Try listing slots manually
softhsm2-util --show-slots
```

If running SoftHSM outside Docker (worker from VS/dotnet run), set:

```bash
export SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf
```

### "Connection refused" when web app tries PostgreSQL

The web app defaults to `Host=localhost;Database=sealforge;...`. Check:

```bash
# Is PostgreSQL running?
docker compose ps postgres

# Is port 5432 exposed?
docker compose port postgres 5432     # should show 0.0.0.0:5432

# If not, add to docker-compose.yml under postgres:
#   ports:
#     - "5432:5432"
```

### "Npgsql.PostgresException: 28P01: password authentication failed"

Wrong DB credentials. Check `.env` or set explicitly:

```bash
export ConnectionStrings__SealForgeDb="Host=localhost;Database=sealforge;Username=postgres;Password=postgres"
```

### Worker starts but doesn't pick up jobs

Check the worker logs:

```bash
docker compose logs sealforge-worker-jsign --tail 50
```

Common issues:

- **Wrong certificate thumbprint** — the worker finds the token but can't
  match the key. Verify with `pkcs11-tool --list-objects` and compare the
  cert's SHA-1 fingerprint.
- **PIN file not mounted** — the worker can't read the token PIN. Check
  `SECRETS_DIR` and the mount mapping in `docker-compose.yml`.
- **Timestamp URL unreachable** — if `WORKER_TIMESTAMP_URL` points to a
  real TSA and you're offline, set it empty in `.env`.

### "The certificate thumbprint does not match any key on the token"

The worker found the token but the thumbprint in `WORKER_CERT_THUMBPRINT`
doesn't match any certificate. Get the correct thumbprint:

```bash
# Export cert from token
CERT_DER=$(mktemp)
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login --pin 12345678 \
    --read-object --type cert --label "sealforge-test-cert" --output-file "$CERT_DER"

# Get SHA-1 thumbprint (no colons, uppercase)
openssl x509 -inform DER -in "$CERT_DER" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
```

Copy the result to `WORKER_CERT_THUMBPRINT` in `.env`.

### VS hot reload not working

Blazor Server hot reload (edit-and-continue) works with `dotnet watch` from
CLI. In Visual Studio:

- Ensure "Hot Reload on File Save" is enabled (Tools → Options →
  Debugging → .NET / C++ Hot Reload)
- Methods with lambdas, async iterators, and some LINQ patterns won't
  hot-reload — the IDE shows a "Rude Edit" warning
- For full rebuild: **Ctrl+Shift+B** then refresh the browser
