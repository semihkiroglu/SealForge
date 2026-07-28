# Local Development & Debugging

SealForge has four components that run together:

| Component | Role | How to debug |
|---|---|---|
| **PostgreSQL 16** | Database | Docker container (always) |
| **reverse-proxy** | nginx TLS termination | Docker container |
| **sealforge-web** | Blazor Server UI + REST API | VS F5 / `dotnet run` |
| **sealforge-worker-jsign** | Background signing worker | Docker container (or `dotnet run`) |

The worker needs a PKCS#11 token — a hardware HSM in production, SoftHSM in development.
`docker-compose.yml` defaults to production HSM paths but **all paths and env vars are
overridable via `.env`** so you can point them at SoftHSM for local dev.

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
│  │  reverse-proxy       │──► web:8080            │
│  │  https://localhost    │                        │
│  └──────────────────────┘                        │
└──────────────────────────────────────────────────┘
```

Web and worker share the same PostgreSQL database. The web enqueues signing jobs;
the worker picks them up, signs via the PKCS#11 token, and stores the result.
Both read/write the same `jobs` table — no HTTP communication between them.

---

## Prerequisites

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

### Windows

- **Docker Desktop** (Linux containers mode) — [docker.com](https://www.docker.com/products/docker-desktop/)
  - After install: Settings → General → "Use WSL 2 based engine" (recommended)
  - Settings → Resources → WSL Integration → enable your distro
- **Visual Studio 2022** v17.12+ (or VS 2025 Preview) with these workloads:
  - ASP.NET and web development
  - .NET desktop development (for MSBuild tooling)
- **.NET 10 SDK** — included with VS 2025; for VS 2022 install separately from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0)
- **SoftHSM2** — two options:

  **Option A: WSL2 (recommended)**
  ```bash
  # Inside your WSL2 distro:
  sudo apt-get install softhsm2 opensc openssl
  ```
  Share the token directory at a path accessible from both WSL and Windows
  (e.g. `/mnt/c/sealforge-dev/softhsm-tokens/`).

  **Option B: Native Windows (vcpkg)**
  ```
  vcpkg install softhsm2
  ```
  Note: PKCS#11 interop with native Windows is more fragile. WSL2 is preferred.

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

Edit `.env` with your text editor and set the SoftHSM overrides:

```env
# ── PostgreSQL (optional — defaults are fine for local dev) ──
# POSTGRES_USER=postgres
# POSTGRES_PASSWORD=postgres

# ── SoftHSM (local dev without hardware HSM) ────────────────
PKCS11_MODULE=/usr/lib/softhsm/libsofthsm2.so
WORKER_CERT_THUMBPRINT=85AADC6657F7BE59F4462174EF50AAB4A4AE3F54
PIN_FILE=./softhsm-pin.txt
WORKER_TIMESTAMP_URL=
SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf

# ── Worker mounts (SoftHSM mode — override defaults) ───────
SECRETS_DIR=.
PKCS11_DIR=/usr/lib/softhsm
TRUST_DIR=./trust
```

Key overrides explained:

- `PKCS11_MODULE` — points to `libsofthsm2.so` instead of production `libeToken.so`
- `WORKER_CERT_THUMBPRINT` — SHA-1 fingerprint from the SoftHSM certificate (no colons)
- `PIN_FILE` — local path to the PIN text file (worker reads it at startup)
- `WORKER_TIMESTAMP_URL` — set empty to skip timestamping during local dev (saves time)
- `SECRETS_DIR` — set to `.` so `token_pin` is found at `./softhsm-pin.txt` (see mount mapping)
- `PKCS11_DIR` — set to `/usr/lib/softhsm` (the directory containing the `.so`)
- `TRUST_DIR` — set to `./trust` (local cert trust store, can be empty for SoftHSM)

> **Windows note:** If using WSL2 SoftHSM, set `PKCS11_MODULE`, `PKCS11_DIR`, and
> `SOFTHSM2_CONF` to their WSL paths (e.g. `/usr/lib/softhsm/libsofthsm2.so`).
> Docker Desktop with WSL2 backend can access WSL filesystem paths.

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

The worker starts in the `worker` profile. If you omit `--profile worker` or set
`COMPOSE_PROFILES=worker`, the worker stays down — useful when debugging the
web app and you don't need signing yet.

Verify the worker found the token:

```bash
docker compose logs sealforge-worker-jsign | grep -i "pkcs11\|token\|thumbprint"
```

You should see lines about loading the PKCS#11 module successfully. If you see
errors about `libeToken.so` not found, check that `.env` is being read —
`docker compose` reads `.env` from the project directory by default.

### 4. Debug the web app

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

#### Windows (Visual Studio)

1. Open `SealForge.sln` in Visual Studio
2. In Solution Explorer, right-click `SealForge.Web` → **Set as Startup Project**
3. Set the connection string — two methods:

   **Method A: launchSettings.json (recommended)**
   The project already has `launchSettings.json` with `http` and `https` profiles
   at `http://localhost:5290` and `https://localhost:7291`. Add the connection
   string to the profile's `environmentVariables`:

   ```json
   "https": {
     "commandName": "Project",
     "applicationUrl": "https://localhost:7291;http://localhost:5290",
     "environmentVariables": {
       "ASPNETCORE_ENVIRONMENT": "Development",
       "ConnectionStrings__SealForgeDb": "Host=localhost;Database=sealforge;Username=postgres;Password=postgres"
     }
   }
   ```

   **Method B: System environment variable**
   ```powershell
   # PowerShell (admin)
   [Environment]::SetEnvironmentVariable(
       "ConnectionStrings__SealForgeDb",
       "Host=localhost;Database=sealforge;Username=postgres;Password=postgres",
       "User"
   )
   ```
   Restart Visual Studio after setting.

4. Select the **https** profile in the VS toolbar dropdown
5. Press **F5** — launches on `https://localhost:7291`
6. Browser opens automatically with the SealForge login page

**How the connection works:**

- Docker Desktop exposes container ports on `localhost` automatically
- Docker Compose maps PostgreSQL internally — no explicit `ports:` needed
  because the default bridge network makes it reachable from Docker Desktop's
  host networking
- If `localhost:5432` doesn't work, check Docker Desktop → Settings →
  Resources → Network → "Expose daemon on tcp://localhost:2375"
- Alternative: add `ports: - "5432:5432"` to the `postgres` service in
  `docker-compose.yml` and run `docker compose up -d` again

**Debugging the worker from Visual Studio:**

The worker is normally a Docker container, but you can also run it locally:

1. Right-click `SealForge.Worker.Jsign` → **Set as Startup Project**
2. Set these env vars in `launchSettings.json` or system env:
   ```
   ConnectionStrings__SealForgeDb=Host=localhost;Database=sealforge;Username=postgres;Password=postgres
   Worker__Pkcs11ModulePath=/usr/lib/softhsm/libsofthsm2.so
   Worker__CertificateThumbprint=<your-thumbprint>
   Worker__PinSecretFilePath=C:\path\to\softhsm-pin.txt
   Worker__TimestampUrl=
   Worker__ArtifactStoragePath=C:\path\to\artifacts
   ```
3. Press **F5**

> Windows native SoftHSM is tricky. Most developers keep the worker in Docker
> and only debug the web app from Visual Studio. The worker's `appsettings.json`
> is minimal — all config comes from env vars injected by Docker Compose.

---

## Environment Variables Reference

All Docker Compose defaults can be overridden in `.env`. The `.env` file is
`gitignore`d — your settings stay local.

### Database

| Variable | Compose default | Description |
|---|---|---|
| `POSTGRES_USER` | `postgres` | PostgreSQL superuser |
| `POSTGRES_PASSWORD` | `postgres` | PostgreSQL password |

### Worker — PKCS#11 / Signing

| Variable | Compose default | Description |
|---|---|---|
| `PKCS11_MODULE` | `/usr/lib/pkcs11/libeToken.so` | PKCS#11 shared library (SoftHSM: `/usr/lib/softhsm/libsofthsm2.so`) |
| `WORKER_CERT_THUMBPRINT` | *(empty)* | SHA-1 certificate thumbprint (no colons, uppercase) |
| `PIN_FILE` | `/run/secrets/token_pin` | Path to file containing token PIN |
| `WORKER_TIMESTAMP_URL` | `http://timestamp.digicert.com` | RFC 3161 TSA URL (empty = skip timestamping) |
| `JSIGN_PATH` | `/usr/local/bin/jsign` | Jsign wrapper script path (in container) |

### Worker — Mount Directories

| Variable | Compose default | Description |
|---|---|---|
| `SECRETS_DIR` | `./secrets` | Host dir with `token_pin` → mounted to `/run/secrets/token_pin` |
| `PKCS11_DIR` | `./pkcs11` | Host dir with HSM drivers → mounted to `/usr/lib/pkcs11` |
| `TRUST_DIR` | `./trust` | Host dir with CA certs → mounted to `/etc/ssl/certs/sealforge` |

### Web App

| Variable | Default | Description |
|---|---|---|
| `ConnectionStrings__SealForgeDb` | `Host=localhost;Database=sealforge;Username=postgres;Password=postgres` | PostgreSQL connection string |
| `SEALFORGE_MAX_UPLOAD_SIZE` | `1024m` | Max upload size (e.g. `512m`, `2g`) |
| `ASPNETCORE_ENVIRONMENT` | `Production` | Set to `Development` for detailed errors |

### Nginx / TLS

| Variable | Compose default | Description |
|---|---|---|
| `SEALFORGE_TLS_MODE` | `external` | TLS mode: `external` (bring your own certs) or `local` (self-signed for dev) |
| `SEALFORGE_PUBLIC_URL` | `https://sealforge.example.com` | Public-facing URL (for generated links) |
| `SEALFORGE_TLS_CERT_FILE` | `/etc/nginx/certs/fullchain.pem` | TLS certificate path |
| `SEALFORGE_TLS_KEY_FILE` | `/etc/nginx/certs/key.pem` | TLS key path |
| `SEALFORGE_MAX_UPLOAD_SIZE` | `1024` | Nginx client_max_body_size (MB) |

### Docker Image Tag

| Variable | Compose default | Description |
|---|---|---|
| `SEALFORGE_IMAGE_TAG` | `v1.0.0-beta.3` | Production image tag (used by `docker-compose.prod.yml` only) |

---

## SoftHSM Setup Details

### What's happening under the hood

The test infrastructure includes two setup scripts:

- `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` — idempotent token setup
- `tests/ci/smoke-test-softhsm.sh` — full E2E smoke test (CI uses this)

Both scripts:

1. Create a SoftHSM token directory with a `softhsm2.conf`
2. Initialize a token (slot) with label `SealForgeTest` and PIN `12345678`
3. Generate an RSA 2048 key pair
4. Create a self-signed X.509 certificate (`/CN=SealForge Test Signing`)
5. Import both into the SoftHSM token
6. Output environment variables for sourcing

The scripts are **idempotent** — run them multiple times safely. If the token
already exists, setup is skipped.

### Manual step-by-step (Linux)

```bash
export TOKEN_DIR=/tmp/sealforge-softhsm-tokens
export TOKEN_LABEL="SealForgeTest"
export TOKEN_PIN="12345678"

mkdir -p "$TOKEN_DIR"

# 1. Create SoftHSM config
cat > "$TOKEN_DIR/softhsm2.conf" <<EOF
directories.tokendir = $TOKEN_DIR
objectstore.backend = file
log.level = ERROR
EOF
export SOFTHSM2_CONF="$TOKEN_DIR/softhsm2.conf"

# 2. Initialize token
softhsm2-util --init-token --free --label "$TOKEN_LABEL" \
    --so-pin "$TOKEN_PIN" --pin "$TOKEN_PIN"

# 3. Generate RSA 2048 key
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 \
    -out "$TOKEN_DIR/test-key.pem"

# 4. Create self-signed certificate
openssl req -new -x509 -key "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-cert.pem" -days 3650 \
    -subj "/CN=SealForge Test Signing/O=SealForge Test/OU=Development"

# 5. Convert key to PKCS#8 (required by softhsm2-util)
openssl pkcs8 -topk8 -nocrypt -in "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-key-pkcs8.pem"

# 6. Import key to token
softhsm2-util --import "$TOKEN_DIR/test-key-pkcs8.pem" \
    --token "$TOKEN_LABEL" --label "sealforge-test-key" \
    --id A1B2 --pin "$TOKEN_PIN"

# 7. Import certificate to token
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --write-object "$TOKEN_DIR/test-cert.pem" \
    --type cert --label "sealforge-test-cert" --id A1B2

# 8. Verify
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --list-objects

# 9. Get thumbprint
openssl x509 -in "$TOKEN_DIR/test-cert.pem" -noout -fingerprint -sha1

# 10. Save PIN to file
echo -n "$TOKEN_PIN" > softhsm-pin.txt
chmod 600 softhsm-pin.txt

# 11. Cleanup key material (token has it now)
rm -f "$TOKEN_DIR/test-key.pem" "$TOKEN_DIR/test-key-pkcs8.pem"
```

### Manual (WSL2 / Windows)

Exactly the same steps — run inside your WSL2 distro. The token directory
must be on a Linux-native filesystem (e.g. `/home/<user>/sealforge-tokens/`).
Don't use `/mnt/c/...` — SoftHSM uses file locking that doesn't work on
Windows drives (9p/drvfs).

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

### "libeToken.so: cannot open shared object file" (worker)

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
