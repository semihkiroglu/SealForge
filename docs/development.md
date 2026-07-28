# Local Development & Debugging

SealForge has four components that run together:
- **PostgreSQL** — database (Docker container)
- **reverse-proxy** — nginx TLS termination (Docker container)
- **sealforge-web** — Blazor Server UI (debug in VS / `dotnet run`)
- **sealforge-worker-jsign** — background signing worker (Docker container)

The worker needs a PKCS#11 token (hardware HSM or SoftHSM). The `docker-compose.yml`
defaults to production HSM but all paths and env vars are overridable via `.env`.

---

## Prerequisites

### Linux

```bash
# Docker Engine + Docker Compose
sudo apt-get install docker docker-compose-v2

# .NET 10 SDK
# https://dotnet.microsoft.com/download/dotnet/10.0

# SoftHSM (for local signing without a hardware token)
sudo apt-get install softhsm2 opensc openssl
```

### Windows

- **Docker Desktop** (Linux containers mode) — [docker.com](https://www.docker.com/products/docker-desktop/)
- **Visual Studio 2022** v17.12+ (or VS 2025 Preview) with .NET 10 SDK
- **SoftHSM2** — install via [vcpkg](https://vcpkg.io/):
  ```
  vcpkg install softhsm2
  ```
  Or use WSL2's SoftHSM and mount the token directory.

---

## Quick Start

### 1. Set up SoftHSM token

```bash
# Linux
bash tests/ci/smoke-test-softhsm.sh
```

This creates a token in `/tmp/sealforge-softhsm-tokens/` and prints the
certificate thumbprint. Save the thumbprint for the `.env` file below.

### 2. Configure `.env`

Copy `.env.example` to `.env` and set the SoftHSM overrides:

```env
# ── SoftHSM (local dev without hardware HSM) ──────────────
PKCS11_MODULE=/usr/lib/softhsm/libsofthsm2.so
WORKER_CERT_THUMBPRINT=<thumbprint-from-step-1>
PIN_FILE=./softhsm-pin.txt
WORKER_TIMESTAMP_URL=
```

### 3. Start the full stack

```bash
docker compose up -d
```

This starts all four services. The worker uses SoftHSM from your `.env`.

### 4. Debug the web app

#### Linux
```bash
cd src/SealForge.Web
dotnet run
# → http://localhost:5290
```

You can also attach a debugger via `debugpy` or VS Code.

#### Windows (Visual Studio)
1. Open `SealForge.sln`
2. Set `SealForge.Web` as startup project
3. **F5** — launches on `https://localhost:7291`
4. The web app connects to PostgreSQL at `localhost:5432` (Docker-hosted)
5. The worker is already running in Docker, processing signing jobs from the DB

> The web app and worker share the same PostgreSQL database. The web enqueues
> signing jobs; the worker picks them up, signs via the PKCS#11 token, and
> stores the result. Everything works without the web app knowing about the
> token.

### 5. Run tests

```bash
dotnet test
```

Tests use Testcontainers for PostgreSQL — no Docker Compose needed.
SoftHSM tests require `softhsm2` installed on the host.

---

## Environment Variables Reference

All compose defaults can be overridden in `.env`:

| `.env` variable | Compose default | Description |
|---|---|---|
| `POSTGRES_USER` | `postgres` | DB user |
| `POSTGRES_PASSWORD` | `postgres` | DB password |
| `PKCS11_MODULE` | `/usr/lib/pkcs11/libeToken.so` | PKCS#11 module path |
| `WORKER_CERT_THUMBPRINT` | *(none)* | Certificate thumbprint |
| `PIN_FILE` | `/run/secrets/token_pin` | PIN file path |
| `WORKER_TIMESTAMP_URL` | `http://timestamp.digicert.com` | TSA URL (empty = no timestamp) |
| `JSIGN_PATH` | `/usr/local/bin/jsign` | Jsign executable path |
| `SECRETS_DIR` | `./secrets` | Directory with token_pin |
| `PKCS11_DIR` | `./pkcs11` | Directory with HSM drivers |
| `TRUST_DIR` | `./trust` | Directory with CA certs |
| `SEALFORGE_IMAGE_TAG` | `v1.0.0-beta.3` | Docker image tag (prod) |

---

## SoftHSM Setup Details

The test infrastructure includes two ways to set up a SoftHSM token:

- `tests/ci/smoke-test-softhsm.sh` — full E2E smoke test (CI uses this)
- `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` — test fixture setup

Both create a temporary SoftHSM token directory, generate an RSA 2048 key pair,
and import a self-signed code-signing certificate.

### Manual Setup

```bash
export TOKEN_DIR=/tmp/sealforge-softhsm-tokens
export TOKEN_LABEL="SealForgeTest"
export TOKEN_PIN="1234"

mkdir -p "$TOKEN_DIR"

# Config
cat > "$TOKEN_DIR/softhsm2.conf" <<EOF
directories.tokendir = $TOKEN_DIR
objectstore.backend = file
log.level = ERROR
EOF

export SOFTHSM2_CONF="$TOKEN_DIR/softhsm2.conf"

# Init token
softhsm2-util --init-token --slot 0 --label "$TOKEN_LABEL" --pin "$TOKEN_PIN" --so-pin "$TOKEN_PIN"

# Get thumbprint
SLOT=$(softhsm2-util --show-slots | grep -oP 'Slot \K[0-9]+' | head -1)
echo "$TOKEN_PIN" > softhsm-pin.txt
```

---

## CI

The CI pipeline (`.github/workflows/test.yml`) installs SoftHSM and configures
the token directly on the runner via `apt-get` + shell scripts. It does not use
Docker Compose.
