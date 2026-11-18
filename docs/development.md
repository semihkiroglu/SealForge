# Local development and debugging

SealForge consists of four components that work together:

| Component | Role | How to debug |
|---|---|---|
| **PostgreSQL 16** | Database | Docker container (always) |
| **nginx** | nginx TLS termination | Docker container |
| **sealforge-web** | Blazor Server UI + REST API | VS F5 / `dotnet run` |
| **sealforge-worker-jsign** | Background signing worker | Docker container (or `dotnet run`) |

The worker needs a PKCS#11 token — a hardware HSM in production, SoftHSM in
development. Container mounts are deployment settings.
Token/module/slot and certificate permissions are managed only from the UI +
PostgreSQL; there is no ENV override.

---

## Table of contents

- [Architecture (debug view)](#architecture-debug-view)
- [Prerequisites](#prerequisites)
  - [Linux](#linux-ubuntu-2404--debian)
- [Quick start](#quick-start)
  - [Set up the SoftHSM token](#1-set-up-the-softhsm-token)
  - [.env configuration](#2-env-configuration)
  - [Start the Docker services](#3-start-the-docker-services)
  - [Debug the web application](#4-debug-the-web-application)
- [Environment variables reference](#environment-variables-reference)
- [SoftHSM setup details](#softhsm-setup-details)
- [Running the tests](#running-the-tests)
- [CI](#ci)
- [Troubleshooting](#troubleshooting)

---

## Architecture (debug view)

```
┌──────────────────────────────────────────────────┐
│  Your machine (VS Code / dotnet run)             │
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

The web and worker share the same PostgreSQL database. The web app queues
signing jobs; the worker picks them up, signs with the PKCS#11 token, and
stores the result. Both read/write the same `jobs` table — there is no HTTP
communication between them.

---

## Prerequisites

### Linux (Ubuntu 24.04 / Debian)

```bash
# Docker Engine + Docker Compose
sudo apt-get install docker.io docker-compose-v2

# .NET 10 SDK
# https://dotnet.microsoft.com/download/dotnet/10.0
# Or with the Microsoft APT feed:
#   https://learn.microsoft.com/dotnet/core/install/linux-ubuntu

# SoftHSM (for local signing without a hardware token)
sudo apt-get install softhsm2 opensc openssl

# Verify
dotnet --version        # 10.0.x
softhsm2-util --version
docker compose version
```

---

## Quick start

### 1. Set up the SoftHSM token

```bash
# Linux — runs the full E2E smoke test script
bash tests/ci/smoke-test-softhsm.sh
```

This script creates a token in a temporary directory, generates an RSA 2048
key pair, imports a self-signed code-signing certificate, signs a test EXE
with Jsign, and verifies the signature with osslsigncode. If it passes,
SoftHSM is working.

For a persistent token that survives across sessions, use the test fixture
directly:

```bash
# Source the setup script output — it prints the environment variables
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
echo "SOFTHSM2_CONF=$SOFTHSM2_CONF"
echo "TOKEN_LABEL=$TOKEN_LABEL"
echo "TOKEN_PIN=$TOKEN_PIN"
```

> **PIN:** The PIN is never written to a plaintext file. Enter the SoftHSM
> token PIN once on the Admin → Tokens page; the browser encrypts the PIN
> with the worker's RSA public key, and the worker stores only the encrypted
> envelope.

### 2. `.env` configuration

Copy the `.env.example` file:

```bash
cp .env.example .env
```

`.env` carries only host-specific paths. **`INTERNAL_API_SECRET` is generated
automatically** — the one-shot `sealforge-secret-init` service writes it (and
the SecretProtector key) to the `app-secrets` volume on first startup; no
`.env` entry is needed. The token module/slot/certificate and timestamp URL
are runtime configuration records in PostgreSQL (`pkcs11.modules`,
`signing.timestamp_url`) and are managed from the Admin UI; environment
overrides have been removed.

```env
# ── PostgreSQL (optional — local dev defaults are sufficient) ──
# POSTGRES_USER=postgres
# POSTGRES_PASSWORD=postgres

# ── Worker mounts ───────────────────────────────────────────
PKCS11_DIR=/usr/lib/softhsm     # SoftHSM host directory → /usr/lib/pkcs11 in the container (ro)
# PKCS11_DIR=./pkcs11           # vendor module directory
TRUST_DIR=./trust
SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf
```

The meaning of the keys:

- `INTERNAL_API_SECRET` — **generated automatically** by
  `sealforge-secret-init` on first startup. To pin a known value
  (rotation/automation), see the
  [deployment guide](deployment-docker-compose.md#secretprotector-key).
- `PKCS11_DIR` — host module directory; mounted **read-only** into the worker
  container at `/usr/lib/pkcs11`.
- `SOFTHSM2_CONF` — SoftHSM configuration file. Applies to host-side tools,
  smoke scripts, and test fixtures; Compose does not forward it to the worker
  container. If you use SoftHSM with the container worker, you must
  additionally provide access to the token directory/configuration from
  inside the container (only the `PKCS11_DIR` directory is mounted at
  `/usr/lib/pkcs11`).
- `TRUST_DIR` — local certificate trust store (`./trust`, may be empty for
  SoftHSM).
- `PIN_FILE` — removed; the plaintext PIN file flow and the
  `secrets/token_pin` mount were deleted. The only PIN path is the
  browser-encrypted envelope on Admin → Tokens.

> **Local dev startup:** no override file is needed — `docker compose up -d`.
> Enter the SoftHSM token PIN once on Admin → Tokens; the worker never reads
> a plaintext PIN file.

#### Fixed `pkcs11/` convention

Keep vendor PKCS#11 modules in the `./pkcs11/` directory inside the repo.
The Compose worker mount is fixed: host `./pkcs11/` becomes
`/usr/lib/pkcs11/` in the container. Add this line to `.env`:

```env
PKCS11_DIR=./pkcs11
```

Then copy the `.so` files into this directory and enter their in-container
paths in the **pkcs11.modules** setting under Admin → Settings → Signing
(one absolute Linux `.so` path per line):

```bash
mkdir -p ./pkcs11
cp /path/to/vendor-module.so ./pkcs11/

# Admin → Settings → Signing (pkcs11.modules):
#   /usr/lib/pkcs11/vendor-module.so
#   /usr/lib/pkcs11/another-module.so
```

OpenSC is the default module candidate. The scanner loads OpenSC together
with the modules in the `pkcs11.modules` list, deduplicates tokens by
serial/label, and keeps the source library in the Admin → Tokens inventory.
The selected token's module/slot/serial/manufacturer identity is stored in
`registered_tokens`; all readable certificates are in the
`token_certificates` inventory (no default certificate is selected). The
single source is the DB/UI.

Before starting Docker, verify that each library matches the Docker Engine
architecture and that its native dependencies resolve:

```bash
file ./pkcs11/*.so
ldd ./pkcs11/vendor-module.so
```

Use an x86_64 `.so` for x86_64 Docker and an aarch64/arm64 `.so` for ARM64
Docker. A Windows `.dll` cannot be used in the Linux worker image. `file`
shows architecture mismatches, and `ldd` shows missing vendor runtime
libraries before you try a worker scan.

### 3. Start the Docker services

```bash
# Start PostgreSQL + web + worker (all four together)
docker compose up -d

# Or only PostgreSQL + worker (debug the web app separately)
docker compose up -d postgres sealforge-worker-jsign

# Check that everything is healthy
docker compose ps
docker compose logs sealforge-worker-jsign | tail -20
```

The worker runs by default in the base stack (only the physical-USB `pcscd`
sidecar is gated behind a profile). If you are not using the USB override, no
`--profile` flag is needed — the worker starts together with web and postgres.

Verify that the worker finds the token:

```bash
docker compose logs sealforge-worker-jsign | grep -i "pkcs11\|token\|thumbprint"
```

You should see lines indicating the PKCS#11 module loaded successfully. If
you see module load failures, check first: whether the module file is in the
host directory and mounted read-only at `/usr/lib/pkcs11` via
`${PKCS11_DIR}`; whether the in-container absolute `.so` path is listed in
the `pkcs11.modules` record under Admin → Settings → Signing; or whether the
vendor library has missing dependencies (`ldd`). OpenSC ships with the image,
so it needs no extra configuration.

### 4. Debug the web application

#### Linux

```bash
# Set the connection string so the locally running web app
# can reach PostgreSQL in Docker:
export ConnectionStrings__SealForgeDb="Host=localhost;Database=sealforge;Username=postgres;Password=postgres"

cd src/SealForge.Web
dotnet run
# → http://localhost:5290
# → https://localhost:7291
```

The `ConnectionStrings__SealForgeDb` env variable overrides `appsettings.json`.
The default in `Program.cs` is `Host=localhost;...`; for the web app running
from the host to reach PostgreSQL in Docker, port 5432 must be published to
the host. The base Compose file publishes only nginx port 443 — it does not
publish the PostgreSQL port. For the host `dotnet run` scenario, open 5432
with a small local override:

```bash
# docker-compose.dev-local.yml (keep it in gitignore)
# services:
#   postgres:
#     ports:
#       - "5432:5432"
docker compose -f docker-compose.yml -f docker-compose.dev-local.yml up -d postgres
```

**Debugging with VS Code:**

1. Open the project root in VS Code
2. Install the C# Dev Kit extension
3. Open `src/SealForge.Web/Program.cs`
4. Press **F5** (or Run → Start Debugging)
5. Select the "C#" environment when prompted
6. Select `SealForge.Web` as the launch project

If there is no `launch.json`, create `.vscode/launch.json`:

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

## Environment variables reference

This section lists infrastructure/bootstrap/deployment values. **Runtime
settings managed through the UI (token/module/slot/certificate selection,
timestamp URL, PIN persistence) have no ENV equivalent**; the single source
is the UI + PostgreSQL. The remaining values use `.env`, and `.env` is in
`gitignore` — your settings stay local.

Unless stated otherwise, the variables below are **optional** — defaults
exist for local dev and minimal deployment.

---

### A. `.env` — Docker Compose shortcut variables

These are the short names you set in `.env`. Docker Compose reads them
directly and injects them into containers as the corresponding long config
keys (§B).

#### Database

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `POSTGRES_USER` | No | `postgres` | PostgreSQL superuser name |
| `POSTGRES_PASSWORD` | No | `postgres` | PostgreSQL superuser password |

#### Internal API (Web ↔ Worker)

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `INTERNAL_API_SECRET` | No (generated automatically) | *(the one-shot `sealforge-secret-init` provisions it)* | Shared secret authenticating Web→worker internal API calls. Generated automatically into the `app-secrets` volume on first startup; read via `AddKeyPerFile`. Pin a known value only for rotation/automation (see the deployment guide) |

#### Worker — PKCS#11 / signing

The token, slot and certificate inventory live in the `registered_tokens` /
`token_certificates` tables; permissions live in the `signing_permissions`
table. UI runtime settings are managed from PostgreSQL. There are no ENV
equivalents or override paths.

| Setting | Default | UI | Behavior |
|---|---|---|---|
| `pkcs11.modules` | Empty | Admin → Settings → Signing | Absolute Linux `.so` paths to scan in addition to OpenSC |
| `signing.timestamp_url` | Empty (no default) | Admin → Settings → Signing | Mandatory timestamp authority, global to all tokens; an empty value blocks signing (no bypass) and is reported as a critical health issue while a token is registered. Token pages show the value read-only |
| Token/slot/certificate inventory | No records | Admin → Tokens | Full inventory, no default certificate |
| Certificate use permission | No permissions | Admin → Signing Permissions | Certificate permission per principal; the request selects an explicit `assignmentId` |
| PIN persistence | Off | Admin → Settings → Signing (`token.pin_persist`) | Persistence of the encrypted PIN envelope / worker RSA key across restarts |

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `PIN_FILE` | — (removed) | — | **Removed** — the plaintext PIN file flow was deleted; the only PIN path is the browser-encrypted envelope |

#### Worker — host mount directories

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SECRETS_DIR` | — (removed) | — | **Removed** — the `token_pin` bind mount was deleted; the PIN is never a plaintext file |
| `PKCS11_DIR` | No | `./pkcs11` | Host directory containing HSM drivers → mounted at `/usr/lib/pkcs11` |
| `TRUST_DIR` | No | `./trust` | Host directory containing CA certificates → mounted at `/etc/ssl/certs/sealforge` |

#### Nginx / TLS

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SEALFORGE_TLS_MODE` | No | `external` | TLS mode: `external` (your own certificate) or `local-self-signed` |
| `SEALFORGE_PUBLIC_URL` | No | `https://sealforge.example.com` | Public URL (for SAN validation and generated links) |
| `SEALFORGE_TLS_CERT_FILE` | No | `/etc/nginx/certs/fullchain.pem` | TLS certificate file path (container path) |
| `SEALFORGE_TLS_KEY_FILE` | No | `/etc/nginx/certs/key.pem` | TLS private key path (container path) |
| `SEALFORGE_MAX_UPLOAD_SIZE` | No | `1024` | Maximum upload size (MiB). Nginx computes `client_max_body_size = this value + 5`. Upper bound: `4096` |

#### Production image release contract

| Variable | Required | Default | Description |
|---|---|---|---|
| `SEALFORGE_IMAGE_VERSION` | No (mandatory for the prod override) | current release tag | Signed release version selected by the production override |
| `SEALFORGE_WEB_IMAGE_DIGEST` | Yes for the production override | — | Web image index digest from the protected release register |
| `SEALFORGE_WORKER_IMAGE_DIGEST` | Yes for the production override | — | Worker image index digest from the protected release register |
| `SEALFORGE_NGINX_IMAGE_DIGEST` | Yes for the production override | — | Nginx image index digest from the protected release register |

The production override combines every image as `tag@sha256:<digest>` and
fails closed when a digest is missing. The current register supports only
linux/arm64; until an amd64 production manifest is published independently
and added to the register, use the signed local-build base Compose path for
local x86_64 development.

#### SoftHSM (local development)

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SOFTHSM2_CONF` | No | — | SoftHSM2 configuration file path. Used by host-side tests and smoke scripts; Compose does not forward it to the worker container (it is absent from compose by default) |

---

### B. .NET configuration keys (kebab case or `__` double underscore)

These are the long config keys read by .NET code. Docker Compose injects most
of them automatically from the `A` shortcuts above.

#### Web application (`SealForge.Web`)

| Configuration key | .env / env var | Default | Required | Description |
|---|---|---|---|---|
| `ConnectionStrings:SealForgeDb` / `ConnectionStrings__SealForgeDb` | `ConnectionStrings__SealForgeDb` | `Host=localhost;...` | Yes | PostgreSQL connection string |
| `SEALFORGE_MAX_UPLOAD_SIZE` | `SEALFORGE_MAX_UPLOAD_SIZE` | `1024m` | No | Maximum request body size. Set the shared environment value as a bare MiB integer (default `1024`, upper bound `4096`); Compose passes it to Web with an `m` suffix. Invalid / over-limit value → container exits at startup |
| `HealthChecks:ArtifactStoragePath` / `HealthChecks__ArtifactStoragePath` | — | `<cwd>/artifacts` | No | Artifact storage path for health checks |
| `HealthChecks:PgDataPath` / `HealthChecks__PgDataPath` | — | _(none)_ | No | PostgreSQL data directory for the disk health check; skipped when unset |
| `HealthChecks:DiskDegradedUsageThreshold` / `HealthChecks__DiskDegradedUsageThreshold` | — | `0.90` | No | Disk usage ratio that triggers the degraded health state |
| `PostgreSqlBackupRestore:PgDumpPath` / `PostgreSqlBackupRestore__PgDumpPath` | — | `pg_dump` | No | pg_dump executable path |
| `PostgreSqlBackupRestore:PgRestorePath` / `PostgreSqlBackupRestore__PgRestorePath` | — | `pg_restore` | No | pg_restore executable path |
| `PostgreSqlBackupRestore:CommandTimeoutSeconds` / `PostgreSqlBackupRestore__CommandTimeoutSeconds` | — | `1800` | No | Backup/restore command timeout (seconds) |
| `PostgreSqlBackupRestore:TemporaryDirectory` / `PostgreSqlBackupRestore__TemporaryDirectory` | — | `<temp>/sealforge-backups` | No | Temporary directory for backup artifacts |
| `PostgreSqlBackupRestore:MaxRestoreBytes` / `PostgreSqlBackupRestore__MaxRestoreBytes` | — | `4294967296` (4 GiB) | No | Maximum accepted bytes for restore |
| `SecretProtector:KeyFilePath` / `SecretProtector__KeyFilePath` | — | `/run/sealforge-secrets/sealforge_protector_key` | No | Path to the exactly 32-byte SecretProtector key file (auto-provisioned by `sealforge-secret-init`) |
| `SecretProtector:FailOnMissingKey` / `SecretProtector__FailOnMissingKey` | — | `true` outside Development/Testing | No | Fail at startup when the key file is missing |
| `SecretProtector:AllowDevelopmentFallback` / `SecretProtector__AllowDevelopmentFallback` | — | `true` only in Development/Testing/IntegrationTest | No | Explicitly allows the deterministic fallback only in approved non-production environments |

#### Worker (`SealForge.Worker.Jsign`)

| Configuration key | .env / env var | Default | Required | Description |
|---|---|---|---|---|
| `ConnectionStrings:SealForgeDb` / `ConnectionStrings__SealForgeDb` | `ConnectionStrings__SealForgeDb` | — (no worker fallback — compose sets it) | **Yes** | PostgreSQL connection string |
| `Worker:PinSecretFilePath` / `Worker__PinSecretFilePath` | — (removed) | — | No | **Removed** — the runtime-only lease path is produced by `JsignSigningTool` from the encrypted PIN store; it is never read from config |
| `Worker:AllowLegacyPinSecretFallback` / `Worker__AllowLegacyPinSecretFallback` | — (removed) | `false` | No | **Removed** — the plaintext PIN file fallback was deleted; the only secret-file lease source is the encrypted PIN store |
| `Worker:InternalApiSecret` / `Worker__InternalApiSecret` | — (automatic) | *(generated by the one-shot `sealforge-secret-init`)* | No | Shared secret of the internal status/PIN API; generated automatically into the shared `app-secrets` volume (`/run/sealforge-secrets`) and read via `AddKeyPerFile`. On mismatch the worker middleware returns 401 |
| `Worker:VerificationTrustStorePath` / `Worker__VerificationTrustStorePath` | — | `/etc/ssl/certs/ca-certificates.crt` | No | Regenerated OS CA bundle used for Authenticode and NuGet verification |
| `Worker:ArtifactStoragePath` / `Worker__ArtifactStoragePath` | — | `/var/lib/sealforge/artifacts` | No | Signed artifact storage path |
| `Worker:SecretsDirectory` / `Worker__SecretsDirectory` | — | `/run/sealforge-secrets` | No | Shared `app-secrets` volume path (internal API secret, read via `AddKeyPerFile`) |
| `Worker:StatusApiPort` / `Worker__StatusApiPort` | — | `8081` | No | Port of the internal status API exposed on the bridge network (not published to the host) |

#### ASP.NET Core built-in

| Configuration key | .env / env var | Default | Required | Description |
|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Production` | No | Environment name. Set to `Development` for detailed error pages |
| `ASPNETCORE_URLS` | `ASPNETCORE_URLS` | `http://+:8080` (compose) | No | URL the web host binds to |
| `DOTNET_ENVIRONMENT` | `DOTNET_ENVIRONMENT` | — | No | Worker environment name (host builder default: `Production`) |

---

### C. Nginx entrypoint — internal / derived variables

These are computed or exported inside the Nginx container at startup. You do
not set them in `.env` — they are derived from the `A` variables above or
extracted from the TLS certificate.

| Variable | Source | Example value | Description |
|---|---|---|---|
| `SEALFORGE_SERVER_NAME` | Derived from `SEALFORGE_PUBLIC_URL` | `sealforge.example.com` | Host extracted from the public URL |
| `SEALFORGE_CLIENT_MAX_BODY_SIZE` | Derived from `SEALFORGE_MAX_UPLOAD_SIZE + 5` | `1029m` | Nginx `client_max_body_size` |
| `SEALFORGE_TLS_FINGERPRINT_SHA256` | Extracted from the certificate | `a1b2c3...` | SHA-256 fingerprint of the DER certificate |
| `SEALFORGE_TLS_SUBJECT` | Extracted from the certificate | `/CN=sealforge.example.com` | Certificate subject DN |
| `SEALFORGE_TLS_ISSUER` | Extracted from the certificate | `/CN=MyCA` | Certificate issuer DN |
| `SEALFORGE_TLS_NOT_BEFORE` | Extracted from the certificate | `Jan 1 00:00:00 2026 GMT` | Certificate validity start |
| `SEALFORGE_TLS_NOT_AFTER` | Extracted from the certificate | `Jan 1 00:00:00 2027 GMT` | Certificate validity end |
| `SEALFORGE_TLS_SAN_MATCHES` | Computed | `true` / `false` | Whether the SAN contains `DNS:<PUBLIC_URL_HOST>` |
| `SEALFORGE_TLS_SELF_SIGNED` | Computed | `true` / `false` | Whether issuer equals subject (self-signed detection) |
| `SEALFORGE_TLS_MODE` | Passed through from Compose | `external` | Mirror of the Compose variable |

These are injected as proxy headers (`X-SealForge-Tls-*`) and consumed by the
`TlsCertificateMetadataService` in the web application for health panel
display and certificate rotation detection.

---

### D. Internal runtime variables (not user-configured)

The application sets these at runtime, never the user.

| Variable | Set by | Description |
|---|---|---|
| `PGPASSWORD` | `PostgreSqlBackupRestoreService` / `InitialSetupRestoreService` | PostgreSQL password for `pg_dump`/`pg_restore` subprocesses. Never placed in process arguments |

---

### E. Docker Compose built-in variable

| Variable | Required | Description |
|---|---|---|
| `COMPOSE_PROFILES` | No | Docker Compose profiles. Only the physical-USB `usb` profile is gated — the worker runs by default. Set `COMPOSE_PROFILES=usb` or use `-f docker-compose.usb.yml` to enable the pcscd sidecar |

---

### F. Test-specific values

The SoftHSM test fixture uses the `SOFTHSM2_CONF` environment variable
(libsofthsm2 reads its configuration during `C_Initialize`).
The output of `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh`
produces `SOFTHSM2_CONF`, `TOKEN_LABEL`, `TOKEN_PIN` and `CERT_ID` values;
the xUnit fixture (`SoftHsmPkcs11TestToken`) sets up its own isolated token
directory, sets `SOFTHSM2_CONF` process-wide, and restores the previous value
on dispose (the test collection is serialized).

The old `WORKER_PKCS11_MODULE_PATH` / `WORKER_CERT_THUMBPRINT` /
`WORKER_TOKEN_PIN` test variables **no longer exist**; because worker
selections come from the UI + PostgreSQL, test helpers set up their own
token directly. These values are for test fixtures only; they do not touch
runtime signing configuration via ENV.

### G. CI/CD publishing boundary

Docker Hub credentials are not stored in GitHub Actions and are not
referenced by any repository workflow. The push trigger of the full test
workflow is limited to the `main` branch only; any workflow that can run on
tags must not contain a `secrets.` reference. The release operator
authenticates on a separately controlled machine, publishes the images
offline, records image index digests in the protected release register, and
supplies those digests to the production pre-flight.

## SoftHSM setup details

SoftHSM emulates a PKCS#11 hardware security module in software. It is used
in development and CI to test the code-signing pipeline without a physical
HSM token.

### Overview

There are two entry points in the test infrastructure:

| Script | Purpose |
|--------|---------|
| `tests/ci/smoke-test-softhsm.sh` | **Fully standalone** E2E smoke test — includes all token setup, creates a test .NET EXE/DLL, signs it with Jsign, and verifies with osslsigncode. CI uses this. |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | Lightweight setup — creates a token and prints the env variables to source. Used by xUnit test fixtures. |

Both are **idempotent** — running them multiple times is safe. If the token
already exists, setup is skipped.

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
(or set the `JSIGN_JAR` env variable in the test wrapper).

**Java 11+** is required for Jsign.

### Quick start (standalone smoke test)

```bash
# From the repo root — tests the full sign+verify pipeline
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

# ── 2. Create the SoftHSM configuration ──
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
# --so-pin   Security Officer PIN (for token management)
# --pin      User PIN (for signing operations)
softhsm2-util --init-token --free --label "$TOKEN_LABEL" \
    --so-pin "$TOKEN_PIN" --pin "$TOKEN_PIN"

# ── 4. Generate an RSA 2048-bit private key ──
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 \
    -out "$TOKEN_DIR/test-key.pem"

# ── 5. Create a self-signed X.509 certificate (10 years) ──
openssl req -new -x509 -key "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-cert.pem" -days 3650 \
    -subj "$CERT_SUBJECT"

# ── 6. Convert the key to PKCS#8 format ──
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

# ── 9. Verify the objects in the token ──
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --list-objects

# Expected output:
#   Public Key Object; RSA 2048 bits
#   label:      sealforge-test-key
#   ID:         a1b2
#   Certificate Object; type = X.509 cert
#   label:      sealforge-test-cert
#   ID:         a1b2

# ── 10. Get the certificate's SHA-1 fingerprint (reference) ──
# Used to verify the Admin → Tokens inventory; not written to .env
# (there is no environment override).
openssl x509 -in "$TOKEN_DIR/test-cert.pem" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
# Example output: 85AADC6657F7BE59F4462174EF50AAB4A4AE3F54

# ── 11. PIN ──
# There is no PIN file. The PIN is entered once on Admin → Tokens; the
# browser encrypts it with WebCrypto, and the worker uses only the encrypted
# envelope and a short-lived /dev/shm lease.

# ── 12. Clean up key material ──
# The key and certificate are in the token now — temporary files are not needed
rm -f "$TOKEN_DIR/test-key.pem" "$TOKEN_DIR/test-key-pkcs8.pem"
```

### Persistent token for development

For a token that survives across sessions (unlike the `mktemp`-based smoke
tests):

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
| SO PIN | `12345678` (same as the user PIN in dev) |
| User PIN | `12345678` |
| Key label | `sealforge-test-key` |
| Key type | RSA 2048-bit |
| Key ID | `A1B2` (lowercase hex in some tools) |
| Certificate label | `sealforge-test-cert` |
| Certificate type | Self-signed X.509 v3 |
| Certificate validity | 10 years (3650 days) |
| Subject | `/CN=SealForge Test Signing/O=SealForge Test/OU=Development` |

### Jsign signing with SoftHSM

Use the repository's real SoftHSM/Jsign E2E tests, which prepare their own
isolated token, key, certificate, and temporary PIN lease:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter 'FullyQualifiedName~SoftHsmSigningE2ETests'
```

These fixtures are not the deployed Worker's PIN provisioning path. For the
application, provision the PIN through Admin → Tokens and select an explicit
Signing Permission. Report any prerequisite skips; SoftHSM success does not
prove physical-token E2E.

---

## Running the tests

```bash
# All tests (from the repo root)
dotnet test

# A specific test project
dotnet test tests/SealForge.Tests

# With a filter
dotnet test --filter "FullyQualifiedName~SigningService"

# Verbose output for debugging
dotnet test -v detailed
```

Tests use **Testcontainers** for PostgreSQL — no Docker Compose is needed for
the database. Testcontainers starts a fresh `postgres:16-alpine` container
for each test run.

SoftHSM-based integration tests require `softhsm2` installed on the host. The
`tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` fixture and the
`SoftHsmPkcs11TestToken` helper set up an isolated token per test class. When
`softhsm2-util` or `libsofthsm2.so` is missing, `[SoftHsmFact]` tests report an
explicit SKIP with that reason instead of failing; CI installs SoftHSM, so the
native path stays covered there. A skipped run is not evidence the PKCS#11 path
was exercised — report prerequisite skips.

---

## CI

The CI pipeline (`.github/workflows/test.yml`) installs SoftHSM and configures
the token directly on the GitHub Actions runner:

```bash
sudo apt-get install -y softhsm2 opensc openssl osslsigncode
chmod +x tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh)"
dotnet test
```

It does **not** use Docker Compose — the tests are self-contained with
Testcontainers.

The smoke test (`tests/ci/smoke-test-softhsm.sh`) also runs in CI as a
separate gate to verify the full sign+verify pipeline.

> This document describes the generic CI architecture. Commits from this
> work carry `[skip ci]`; no "CI passed" claim is made here for any run.

---

## Troubleshooting

### "PKCS#11 module: cannot open shared object file" (worker)

The worker cannot open the configured module inside the container. Check in
order:

1. Is the vendor module on the host under `./pkcs11/` (or `${PKCS11_DIR}`)
   and mounted read-only into the worker as `/usr/lib/pkcs11`?
2. Is the module path listed in the `pkcs11.modules` record under
   Admin → Settings → Signing as an in-container absolute `.so` path?
3. OpenSC comes as the default in the worker image; no extra configuration
   is needed for the in-image module.
4. Does the library architecture match the Docker Engine architecture and do
   its native dependencies resolve (`file`, `ldd`)?

Then restart with `docker compose down && docker compose up -d`. There is no
`.env` override for module/slot/certificate.

### "No slot with a token was found" (SoftHSM)

The SoftHSM config was not found. On the host side (if the worker runs via
`dotnet run`), `SOFTHSM2_CONF` must be set. Check:

```bash
# Does the token directory exist?
ls /tmp/sealforge-softhsm-tokens/

# Is SOFTHSM2_CONF set?
echo $SOFTHSM2_CONF

# List slots manually
softhsm2-util --show-slots
```

If you run SoftHSM outside Docker, set:

```bash
export SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf
```

If you use SoftHSM with the container worker, remember: Compose mounts only
the `PKCS11_DIR` directory at `/usr/lib/pkcs11` and does not forward
`SOFTHSM2_CONF` into the container; you must provide access to the token
directory/configuration separately.

### "Connection refused" when the web application connects to PostgreSQL

The web application uses `Host=localhost;Database=sealforge;...` by default.
For the web app running from the host, 5432 must be published — the base
Compose does not do this. Check:

```bash
# Is PostgreSQL running?
docker compose ps postgres

# Is 5432 published to the host? (no, in the base compose)
docker compose port postgres 5432

# If not, publish it with a local override:
#   services:
#     postgres:
#       ports:
#         - "5432:5432"
```

### "Npgsql.PostgresException: 28P01: password authentication failed"

Wrong DB credentials. Check `.env` or set explicitly:

```bash
export ConnectionStrings__SealForgeDb="Host=localhost;Database=sealforge;Username=postgres;Password=postgres"
```

### Worker starts but does not pick up jobs

Look at the worker logs:

```bash
docker compose logs sealforge-worker-jsign --tail 50
```

Common causes:

- **Certificate/key mismatch** — the worker finds the token but cannot bind
  the authorized certificate. Verify the objects with
  `pkcs11-tool --list-objects` and refresh the Admin → Tokens inventory.
- **PIN envelope cannot be read** — the encrypted PIN envelope is missing or
  stale. Re-enter the PIN on Admin → Tokens; the plaintext PIN file flow
  (and the `SECRETS_DIR` mount) has been removed.
- **Timestamp URL unreachable** — update the `signing.timestamp_url` record
  under Admin → Settings. **Do not leave it empty:** a blank/empty timestamp
  URL blocks signing (fail-closed); there is no path that skips or disables
  the timestamp.
- **Queued job rejected** — the permission may have been revoked/disabled,
  the token retired, or the principal deactivated; check the
  `SIGNING_PERMISSION_DENIED` ErrorCode from Admin Jobs.

### "No certificate matches the authorized signing key"

The worker found the token, but the authorized certificate does not match any
key in the token. Compare the token inventory with the certificate assigned
to the signing principal:

```bash
# Export the certificate from the token
CERT_DER=$(mktemp)
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login --pin 12345678 \
    --read-object --type cert --label "sealforge-test-cert" --output-file "$CERT_DER"

# SHA-1 fingerprint (no colons, uppercase)
openssl x509 -inform DER -in "$CERT_DER" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
```

If the fingerprint does not match the Admin → Tokens inventory, rescan /
re-register the token; certificate selection and permissions are managed
from the Admin UI, not written to `.env`.
