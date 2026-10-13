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

---

## Quick Start

### 1. Set up SoftHSM token

```bash
# Linux — runs the full E2E smoke test script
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

> **PIN entry:** the dev override is gone — the browser-encrypted blob
> (Admin → Tokens) is the single PIN path in dev too. Enter the SoftHSM
> token PIN there once; it is never written to a file.

Key overrides explained:

- `INTERNAL_API_SECRET` — **auto-generated** by `sealforge-secret-init` on
  first start. To pin a known value (rotation/automation), see
  [deployment guide](deployment-docker-compose.md#secretprotector-key).
- `PKCS11_MODULE` — points to the SoftHSM module **as mounted inside the
  worker container** (`/usr/lib/pkcs11/` is the fixed mount target of
  `PKCS11_DIR`; `PKCS11_DIR=/usr/lib/softhsm` mounts the host's SoftHSM dir
  there)
- `WORKER_CERT_THUMBPRINT` — SHA-1 fingerprint from the SoftHSM certificate (no colons).
  Optional: token selection happens in the Admin UI
  (Admin → Tokens); the thumbprint only pins the certificate when set.
- `PIN_FILE` — removed. The plaintext PIN-file flow (and its `secrets/token_pin`
  bind mount) was deleted; the browser-encrypted blob is the only PIN path.
- `WORKER_TIMESTAMP_URL` — set empty to skip timestamping during local dev (saves time)
- `PKCS11_DIR` — set to `/usr/lib/softhsm` (the host directory containing the `.so`; mounted to `/usr/lib/pkcs11` in the container)
- `TRUST_DIR` — set to `./trust` (local cert trust store, can be empty for SoftHSM)

> **Start command for local dev:** no override file needed — `docker compose
> up -d` runs the encrypted PIN store in dev too. Enter the SoftHSM token PIN
> once in Admin → Tokens; the worker never reads a plaintext PIN file.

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
`.so`. A `.dll` is not usable by the Linux worker image.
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
| `WORKER_CERT_THUMBPRINT` | No (optional) | *(empty)* | SHA-1 certificate thumbprint (uppercase hex, no colons). Optional — token selection happens in the Admin UI; when set, pins the certificate |
| `WORKER_CERT_LABEL` | No | *(empty)* | Optional PKCS#11 `CKA_LABEL` passed to Jsign as `--alias` |
| `PKCS11_SLOT` | No | *(empty)* | Optional slot ID; worker auto-detects the first token-present slot when empty |
| `PKCS11_CONFIG` | No | *(empty)* | Optional deployer-provided SunPKCS11 config file; worker generates one from module/slot when unset |
| `PIN_FILE` | — (removed) | — | No | **Removed** — the plaintext PIN-file flow was deleted; the browser-encrypted blob is the only PIN path |
| `WORKER_TIMESTAMP_URL` | No | `http://timestamp.digicert.com` | RFC 3161 TSA URL. Set empty to skip timestamping |

#### Worker — Host Mount Directories

| Variable | Required | Compose default | Description |
|---|---|---|---|
| `SECRETS_DIR` | — (removed) | — | **Removed** — the `token_pin` bind mount was deleted; the PIN is never a plaintext file |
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

#### Production Image Release Contract

| Variable | Required | Default | Description |
|---|---|---|---|
| `SEALFORGE_IMAGE_VERSION` | No (required for prod override) | current release tag | Signed release version selected by the production override |
| `SEALFORGE_WEB_IMAGE_DIGEST` | Yes for production override | — | Exact web image index digest from the protected release register |
| `SEALFORGE_WORKER_IMAGE_DIGEST` | Yes for production override | — | Exact worker image index digest from the protected release register |
| `SEALFORGE_NGINX_IMAGE_DIGEST` | Yes for production override | — | Exact nginx image index digest from the protected release register |

The production override composes each image as `tag@sha256:<digest>` and
fails closed when a digest is missing. The current register supports
linux/arm64 only; use the signed local-build base Compose path for local
x86_64 development until an amd64 production manifest is independently
published and registered.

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
| `Worker:Pkcs11ModulePath` / `Worker__Pkcs11ModulePath` | `PKCS11_MODULE` | OpenSC / Admin selection | No | Optional deployment override; UI persists the chosen source module |
| `Worker:CertificateThumbprint` / `Worker__CertificateThumbprint` | `WORKER_CERT_THUMBPRINT` | Admin selection | No | Optional deployment override of the UI-selected certificate SHA-1 thumbprint |
| `Worker:CertificateLabel` / `Worker__CertificateLabel` | `WORKER_CERT_LABEL` | Admin selection | No | Optional deployment override of the PKCS#11 `CKA_LABEL` used by Jsign |
| `Worker:Pkcs11Slot` / `Worker__Pkcs11Slot` | `PKCS11_SLOT` | Admin selection | No | Optional deployment override of the selected slot |
| `Worker:Pkcs11ConfigPath` / `Worker__Pkcs11ConfigPath` | `PKCS11_CONFIG` | — | No | Optional SunPKCS11 config; generated when unset |
| `Worker:PinSecretFilePath` / `Worker__PinSecretFilePath` | — (removed) | — | No | **Removed** — runtime-only lease path set by `JsignSigningTool` from the encrypted PIN store; never read from configuration |
| `Worker:AllowLegacyPinSecretFallback` / `Worker__AllowLegacyPinSecretFallback` | — (removed) | `false` | No | **Removed** — the plaintext PIN-file fallback was deleted; the encrypted PIN store is the only secret-file lease provider |
| `Worker:InternalApiSecret` / `Worker__InternalApiSecret` | — (auto-provisioned) | *(generated by `sealforge-secret-init` into `app-secrets`)* | No | Shared secret for the internal status/PIN API; auto-generated into the shared `app-secrets` volume (`/run/sealforge-secrets`), read via `AddKeyPerFile`. Worker middleware returns 401 on mismatch |
| `Worker:TimestampUrl` / `Worker__TimestampUrl` | `WORKER_TIMESTAMP_URL` | `http://timestamp.digicert.com` | No | RFC 3161 timestamp authority URL |
| `Worker:VerificationTrustStorePath` / `Worker__VerificationTrustStorePath` | — | `/etc/ssl/certs/ca-certificates.crt` | No | Rebuilt OS CA bundle used by Authenticode and NuGet verification |
| `Worker:ArtifactStoragePath` / `Worker__ArtifactStoragePath` | — | `/var/lib/sealforge/artifacts` | No | Signed artifact storage path |
| `Worker:SecretsDirectory` / `Worker__SecretsDirectory` | — | `/run/sealforge-secrets` | No | Shared `app-secrets` volume path (internal API secret, read via `AddKeyPerFile`) |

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

### G. CI/CD publication boundary

Docker Hub credentials are not stored in GitHub Actions and are not referenced
by any repository workflow. The full test workflow's push trigger is restricted
to `main`; any workflow that can run on a tag must remain free of `secrets.`
references. The release operator authenticates on a separately controlled
machine, publishes images offline, records the image index digests in the
protected release register, and supplies those digests to the production
preflight.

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
