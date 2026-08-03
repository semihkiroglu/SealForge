# SealForge Deployment — Docker Compose

## Overview

SealForge ships with a reference Docker Compose configuration for single-host deployment.

| Path | Use case |
|------|----------|
| `docker-compose.yml` (base) | Development, testing, custom builds |
| `docker-compose.prod.yml` (override) | Production — pre-built images from Docker Hub |
| `docker-compose.usb.yml` (optional override) | Physical SafeNet eToken 5110+ CC passthrough |

**Usage:**

```bash
# Local / test (build from source)
docker compose up -d

# Local / test with USB token
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d

# Production (Docker Hub images)
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d

# Production with USB token
docker compose -f docker-compose.yml -f docker-compose.prod.yml -f docker-compose.usb.yml up -d
```

## Services

| Service | Image | Public port | Purpose |
|---------|-------|-------------|---------|
| `nginx` | Build (local) / `docker.io/semihkiroglu/sealforge:nginx-*` (production) | 443 (HTTPS) | TLS termination, routing to web |
| `sealforge-web` | sealforge-web:latest | none (internal) | REST API, Admin UI |
| `sealforge-worker-jsign` | sealforge-worker:latest | none (8081 internal only) | Jsign signing/verification and token status |
| `postgres` | postgres:16-alpine | none (internal) | Database |

## Proxy Trust Boundary

Both Compose files put the services on the dedicated `172.30.0.0/24` network. The reverse proxy uses the fixed address `172.30.0.2`, and the Web service trusts that address as its only non-loopback forwarded-header proxy. The Web service is not published directly to the host.

Nginx replaces `X-Forwarded-For` with the socket peer address (`$remote_addr`) instead of appending to a client-supplied chain. ASP.NET Core then applies the forwarded headers only when the direct peer matches the configured trusted proxy boundary. Do not add broad private-network ranges to `ForwardedHeaders:KnownNetworks` unless every address in that range is an operator-controlled proxy.

## Prerequisites

1. **Docker** 24+ and **Docker Compose** v2+.
2. **PKCS#11 middleware** (vendor-provided `.so` file) — not bundled.
3. **Token PIN file** — create as owner-only readable (`chmod 0400`), owned by the container's non-root user (UID 1654).
4. **SecretProtector key** — exactly 32 raw random bytes, owner-only readable (`chmod 0400`), owned by the container's non-root user (UID 1654).
5. **Trust certificates** — CA certificates for certificate chain building.
6. **HTTPS certificate** for the reverse proxy — see [TLS/HTTPS Configuration](#tlshttps-configuration).

### Windows (Docker Desktop)

SealForge runs on **Windows Docker Desktop** in **Linux container mode**. Tested on x64 and ARM64-based Windows machines.

**Git line endings:**

Clone the repo **before** any file operations:

```bash
git config core.autocrlf false
git clone <repo> sealforge
```

The `.gitattributes` file in the repo root ensures shell scripts, YAML, and Markdown files keep LF line endings regardless of host platform.

**Docker Desktop setup:**

1. Install [Docker Desktop for Windows](https://docs.docker.com/desktop/setup/install/windows-install/) (enable Linux container mode).
2. In Docker Desktop Settings → **Resources → File Sharing**, ensure your project directory (e.g., `C:\Projects\`) is shared.
3. From PowerShell or CMD:

```powershell
cd C:\Projects\sealforge
docker compose up -d
```

> **Notes for Windows users:**
> - `chmod` does not work on Windows — file permissions (PIN file, SecretProtector key) are handled **inside the Linux container** via Dockerfile or entrypoint. The PEM file is read by the container process running as UID 1654.
> - `tmpfs` mounts work in Linux container mode (used for `/run/nginx-certs`).
> - Volume paths are translated automatically by Docker Desktop — Windows paths (`C:\...`) map correctly to Linux paths inside the container.
> - Images are built as multi-arch (`linux/amd64`, `linux/arm64`) — Docker automatically selects the correct architecture for the host.
> - If you encounter permission errors on bind-mounted files inside the container, ensure Docker Desktop has file sharing enabled for your project root.

## Directory Layout

```
sealforge-deployment/
├── docker-compose.yml
├── docker-compose.prod.yml    (override — Docker Hub images)
├── .env
├── certs/
│   ├── fullchain.pem        (HTTPS certificate — production; see TLS section)
│   └── key.pem              (HTTPS certificate private key — production)
├── deploy/
│   └── nginx/
│       └── default.conf
├── secrets/
│   ├── token_pin            (chmod 0400, UID 1654 — worker only)
│   └── sealforge_protector_key  (chmod 0400, UID 1654 — web only)
├── pkcs11/
│   └── your-module.so       (your PKCS#11 middleware, e.g. libeToken.so)
├── trust/
│   ├── ca-bundle.crt
│   └── ...                  (additional CA certificates)
└── artifacts/                (shared volume)
```

## Configuration

Create a `.env` file in the deployment directory:

```env
# PostgreSQL
POSTGRES_USER=postgres
POSTGRES_PASSWORD=change-me

# Worker: PKCS#11 HSM (production)
PKCS11_MODULE=/usr/lib/pkcs11/your-module.so   # e.g. libeToken.so for SafeNet eToken 5110
WORKER_CERT_THUMBPRINT=ABC123DEF456
PIN_FILE=/run/secrets/token_pin
WORKER_TIMESTAMP_URL=http://timestamp.digicert.com

# Worker: directory mount overrides (paths on Docker host)
# SECRETS_DIR=./secrets
# PKCS11_DIR=./pkcs11
# TRUST_DIR=./trust

# Docker Hub images (only used with docker-compose.prod.yml override)
# SEALFORGE_IMAGE_TAG=v1.0.0-beta.3
```

## SecretProtector Key

The `sealforge_protector_key` file protects DB-stored secrets (MFA TOTP secrets, LDAP bind credentials, etc.). Generate it before first deployment.

The key must be **exactly 32 raw random bytes**. PEM, Base64, hex, or text formats are rejected.

### Linux

```bash
# Generate 32 random raw bytes for the secret file
openssl rand -out secrets/sealforge_protector_key 32
sudo chown 1654:1654 secrets/sealforge_protector_key
sudo chmod 0400 secrets/sealforge_protector_key
```

### Windows (PowerShell)

```powershell
# Create secrets directory if it doesn't exist
New-Item -ItemType Directory -Force -Path secrets

# Generate 32 random raw bytes
$key = [byte[]]::new(32)
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($key)
[System.IO.File]::WriteAllBytes("$pwd\secrets\sealforge_protector_key", $key)
```

> File permissions are handled inside the Linux container — the bind-mounted file on the Windows host does not need `chmod`/`chown`. See the Windows notes above.

### Verification

```bash
# Confirm the file is exactly 32 bytes
wc -c secrets/sealforge_protector_key
# Expected output: 32 secrets/sealforge_protector_key
```

This key is mounted into the web container only — the worker does not access it. **Keep this key safe.** If lost, existing TOTP secrets and LDAP bind credentials become unrecoverable.

## DataProtection Key Persistence

ASP.NET DataProtection keys are stored at `/var/lib/sealforge/dataprotection-keys` inside the web container. In production, mount a persistent volume at this path to avoid the "ephemeral key" warning on restart and preserve encrypted authentication/session cookies across container restarts. The development compose file uses the container's ephemeral filesystem by default — keys regenerate on restart, which is acceptable for local/testing workflows.

## Deployment Steps

### Local / Test (build from source)

```bash
# 1. Clone deployment files
git clone <repo> sealforge
cd sealforge

# 2. Prepare environment and secrets
cp .env.example .env
nano .env   # configure passwords and settings

# 3. Place secrets
echo -n 'your-pin-here' > secrets/token_pin
sudo chown 1654:1654 secrets/token_pin && sudo chmod 0400 secrets/token_pin
openssl rand -out secrets/sealforge_protector_key 32
sudo chown 1654:1654 secrets/sealforge_protector_key && sudo chmod 0400 secrets/sealforge_protector_key

> **Windows (PowerShell):** Replace `echo -n` with `'your-pin-here' | Out-File -NoNewline secrets/token_pin`. For the key file, use the PowerShell snippet from the [SecretProtector Key](#secretprotector-key) section above. File permissions are handled inside the container.

# 4. Place PKCS#11 middleware
cp /path/to/your-module.so pkcs11/   # e.g. libeToken.so for SafeNet eToken 5110

# 5. Place trust certificates
cp /path/to/ca-bundle.crt trust/

# 6. TLS mode: default is external (requires ./certs/fullchain.pem + ./certs/key.pem).
#    For local/demo/lab without production certs, set explicitly:
#    export SEALFORGE_TLS_MODE=local-self-signed
#    See TLS/HTTPS Configuration section for details.

# 7. Start (builds images locally)
docker compose up -d

# 8. Verify
docker compose ps
curl -k https://localhost/health
```

### Production (Docker Hub images)

```bash
# 1. Clone deployment files
git clone <repo> sealforge
cd sealforge

# 2. Prepare environment and secrets (same as above)

# 3. Set desired image tag (optional — defaults to v1.0.0-beta.3)
export SEALFORGE_IMAGE_TAG=v1.0.0

# 4. Start using pre-built Docker Hub images
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d

# 5. Verify
docker compose -f docker-compose.yml -f docker-compose.prod.yml ps
curl -k https://localhost/health
```

Available image tags on Docker Hub:

| Image | Docker Hub repository |
|-------|-----------------------|
| `sealforge-web` | `docker.io/semihkiroglu/sealforge:web-*` |
| `sealforge-worker-jsign` | `docker.io/semihkiroglu/sealforge:worker-jsign-*` |
| `sealforge-nginx` | `docker.io/semihkiroglu/sealforge:nginx-*` |

The image tag is configurable via the `SEALFORGE_IMAGE_TAG` environment variable (default: `v1.0.0-beta.3`).

Example overriding the tag:

```bash
SEALFORGE_IMAGE_TAG=v2.0.0 \
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d
```

## Worker-Only Mounts

The following mounts are defined **only** on the `sealforge-worker-jsign` service:

| Host path | Container path | Mode | Purpose |
|-----------|---------------|------|---------|
| `${SECRETS_DIR:-./secrets}/token_pin` | `/run/secrets/token_pin` | `ro` | Token PIN |
| `${PKCS11_DIR:-./pkcs11}` | `/usr/lib/pkcs11` | `ro` | PKCS#11 vendor middleware |
| `${TRUST_DIR:-./trust}` | `/etc/ssl/certs/sealforge` | `ro` | Trust CA certificates |
| `artifacts:/var/lib/sealforge/artifacts` | — | `rw` | Artifact storage volume |

At worker startup, approved `.crt` files are imported into `/etc/ssl/certs/ca-certificates.crt`. The worker uses that rebuilt bundle to validate signer and timestamp chains for EXE/DLL/MSI artifacts and NuGet package signatures; see [Trust Store Guide](trust-store-guide.md).

## Privileged Mode

**Privileged mode is not the default** and should be avoided. Some USB token devices may require it. If necessary:

```yaml
sealforge-worker-jsign:
  # ... other config ...
  privileged: true   # last resort — prefer device mapping
```

Documented as a warning in the health dashboard when detected.

## TLS/HTTPS Configuration

SealForge uses Nginx for TLS termination. The reverse proxy validates, copies, and injects certificate metadata at startup.

### TLS Modes

| Mode | Env value | Default | Use case |
|------|-----------|---------|----------|
| External (production) | `external` | **Yes** | Production certificates from a CA (public, private, or internal AD CS). |
| Local self-signed | `local-self-signed` | No | Local dev, demo, or lab environments. Generates a self-signed cert automatically. |

Set via `SEALFORGE_TLS_MODE`:

```bash
# Default (external):
docker compose up -d

# Explicit opt-in to local self-signed:
SEALFORGE_TLS_MODE=local-self-signed docker compose up -d
```

In `local-self-signed` mode, Nginx generates a self-signed certificate valid for 365 days, stored in the persistent `nginx-local-certs` volume. On container restart, the same certificate is reused if it already exists. **This mode is for local development, demo, or lab environments only — not for production use.**

### Certificate Provisioning (Production)

For `external` (production) mode, place your certificate and private key in `./certs/`:

| File | Default path | Purpose |
|------|-------------|---------|
| Full chain cert | `./certs/fullchain.pem` | X.509 certificate including any intermediate CA chains |
| Private key | `./certs/key.pem` | TLS private key (must match the certificate) |

**Legacy fallback:** If `fullchain.pem` is not found, Nginx falls back to `./certs/sealforge.crt` and `./certs/sealforge.key` for backward compatibility.

**Private/internal CA support:** SealForge is designed for internal deployments. Certificates issued by AD CS, other private/internal CAs, or enterprise PKI are fully supported. A public/global CA is not required.

**Client browser trust:** SealForge **cannot verify** that clients trust the issuing CA. The operator must deploy the issuing CA's root certificate to all client machines (browsers, CI/CD runners, API consumers). This is standard for internal PKI deployments.

### Certificate Validation (Fail-Closed)

At startup, the Nginx entrypoint performs these checks and **exits with failure** if any fail:

1. **File existence** — cert and key files exist at the configured paths.
2. **Parse validity** — certificate parses as valid X.509; key parses as RSA or EC.
3. **Public-key match** — the certificate and key share the same public key (SHA-256 digest comparison).
4. **Validity period** — `notBefore` is in the past; `notAfter` is in the future.
5. **SAN match** — subjectAltName contains `DNS:<SEALFORGE_PUBLIC_URL_HOST>`. Mismatch is a fatal error.

All checks are **fail-closed**: any failure prevents Nginx from starting, ensuring no unsecured or misconfigured TLS state.

### Runtime Certificates

At startup, Nginx copies the validated certificate and key to `/run/nginx-certs/` (a tmpfs mount). Nginx uses these runtime copies, **not** the live-mounted input files. This means:

- **File changes after startup are not hot-applied.** If you replace the certificate files in `./certs/`, Nginx does not pick them up automatically.
- **To replace a certificate:** restart the nginx container **and** the sealforge-web container. If only Nginx restarts with a new certificate, the Web/API detects the changed TLS fingerprint and blocks signing jobs until sealforge-web also restarts (see [TLS Metadata Cache](#tls-metadata-cache)).

### TLS Private Key Boundary

**Only the nginx container** mounts the TLS private key:

| Container | TLS cert/key access |
|-----------|-------------------|
| `nginx` | Mounts `./certs/` (read-only). Accesses cert and key for TLS termination. |
| `sealforge-web` | **Never** mounts TLS cert or key files. Receives only public metadata via proxy headers. |
| `sealforge-worker-jsign` | **Never** mounts TLS cert or key files. No TLS key access. |

This isolation ensures that if the Web or Worker containers are compromised, the TLS private key remains protected.

### Proxy Metadata Headers

Nginx injects the following headers to pass **public-only** TLS metadata to the Web container:

| Header | Content | Contains secrets? |
|--------|---------|-------------------|
| `X-SealForge-Tls-Mode` | `external` or `local-self-signed` | No |
| `X-SealForge-Tls-Subject` | Certificate subject DN | No |
| `X-SealForge-Tls-Issuer` | Certificate issuer DN | No |
| `X-SealForge-Tls-Not-Before` | Validity start timestamp | No |
| `X-SealForge-Tls-Not-After` | Validity end timestamp | No |
| `X-SealForge-Tls-Fingerprint-Sha256` | SHA-256 fingerprint of the DER certificate | No |
| `X-SealForge-Tls-San-Matches-Public-Url` | `true`/`false` | No |
| `X-SealForge-Tls-Self-Signed` | `true`/`false` | No |

**These headers contain no secrets.** The private key is never exposed in HTTP headers or environment variables.

The Web container accepts these headers **only from trusted IPs** (loopback, RFC 1918 private ranges, link-local, and unique-local IPv6). Headers from public IPs are silently ignored.

### TLS Metadata Cache

The Web container caches TLS certificate metadata from the first trusted proxied request after startup. Once cached:

- The fingerprint is compared on every incoming proxied request.
- If the fingerprint changes (certificate replaced without restarting sealforge-web), the service sets a **blocker** that prevents new signing jobs.
- The blocker message reads: *"TLS certificate changed after SealForge Web startup. Restart sealforge-web so the application can re-validate and cache the active TLS certificate before signing resumes."*
- To clear the blocker, restart both:
  ```bash
  docker compose restart nginx sealforge-web
  ```
- Certificate expiry within 30 days also produces a health dashboard warning (non-blocking).

## Important Notes

- The web container **must not** mount the PIN file, PKCS#11 module, or Jsign.
- The worker exposes **no public ports**.
- The reverse proxy is the only public-facing service.
- Upload size is configured via `SEALFORGE_MAX_UPLOAD_SIZE` (default `1024m`, hard cap `4096m`). Invalid or over-cap values cause the web container to exit on startup. The Nginx reverse proxy is pre-configured with a matching limit (`client_max_body_size 1029m` — 1024m + 5 MiB overhead for multipart headers).
- SafeNet/Thales middleware is not bundled — deployers mount it.
- Jsign is bundled in the worker image with version pinning.
- Docker Hub images are published via the `Publish Docker Hub images` GitHub Actions workflow. See `.github/workflows/docker-hub-publish.yml` for details.
- GitHub Actions secrets required for publishing: `DOCKERHUB_USERNAME`, `DOCKERHUB_TOKEN`.
