# SealForge Deployment — Docker Compose

## Overview

SealForge ships with a reference Docker Compose configuration for single-host deployment.

Two deployment paths are supported:

| Path | Compose file(s) | Use case |
|------|-----------------|----------|
| **Local / test (build)** | `docker-compose.yml` | Development, testing, custom builds |
| **Production (Docker Hub)** | `docker-compose.prod.yml` (standalone) | Pre-built images from Docker Hub |

## Services

| Service | Image | Public port | Purpose |
|---------|-------|-------------|---------|
| `reverse-proxy` | nginx:alpine | 443 (HTTPS) | TLS termination, routing to web |
| `sealforge-web` | sealforge-web:latest | none (internal) | REST API, Admin UI |
| `sealforge-worker-jsign` | sealforge-worker:latest | none | Jsign signing/verification |
| `postgres` | postgres:16-alpine | none (internal) | Database |

## Prerequisites

1. **Docker** 24+ and **Docker Compose** v2+.
2. **PKCS#11 middleware** (vendor-provided `.so` file) — not bundled.
3. **Token PIN file** — create as owner-only readable (`chmod 0400`), owned by the container's non-root user (UID 1654).
4. **SecretProtector key** — at least 32 random bytes, owner-only readable (`chmod 0400`), owned by the container's non-root user (UID 1654).
5. **Trust certificates** — CA certificates for certificate chain building.
6. **HTTPS certificate** for the reverse proxy — place files in `./certs/` directory.

## Directory Layout

```
sealforge-deployment/
├── docker-compose.yml
├── docker-compose.prod.yml    (standalone — production Docker Hub images)
├── .env
├── certs/
│   ├── sealforge.crt        (HTTPS certificate for reverse proxy)
│   └── sealforge.key        (HTTPS certificate private key)
├── deploy/
│   └── nginx/
│       └── default.conf
├── secrets/
│   ├── token_pin            (chmod 0400, UID 1654 — worker only)
│   └── sealforge_protector_key  (chmod 0400, UID 1654 — web only)
├── pkcs11/
│   └── libeToken.so         (vendor PKCS#11 middleware)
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
POSTGRES_DB=sealforge

# Web
ASPNETCORE_URLS=http://+:8080
ConnectionStrings__SealForgeDb=Host=postgres;Database=sealforge;Username=postgres;Password=change-me
SEALFORGE_MAX_UPLOAD_SIZE=1024m

# Worker
Worker__Pkcs11ModulePath=/usr/lib/pkcs11/libeToken.so
Worker__CertificateThumbprint=ABC123DEF456
Worker__PinSecretFilePath=/run/secrets/token_pin
Worker__TimestampUrl=http://timestamp.digicert.com
Worker__ArtifactStoragePath=/var/lib/sealforge/artifacts

# Docker Hub images (only used with docker-compose.prod.yml)
# SEALFORGE_IMAGE_TAG=v1.0.0
```

## SecretProtector Key

The `sealforge_protector_key` file protects DB-stored secrets (MFA TOTP secrets, LDAP bind credentials, etc.). Generate it before first deployment:

```bash
# Generate 32 random raw bytes for the secret file
openssl rand -out secrets/sealforge_protector_key 32
sudo chown 1654:1654 secrets/sealforge_protector_key
sudo chmod 0400 secrets/sealforge_protector_key
```

This key is mounted into the web container only — the worker does not access it.

## DataProtection Key Persistence

ASP.NET DataProtection keys are persisted to a named volume (`dataprotection-keys`) mounted at `/var/lib/sealforge/dataprotection-keys` in the web container. This avoids the "ephemeral key" warning on every restart and preserves encrypted authentication/session cookies across container restarts. No additional setup required.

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

# 4. Place PKCS#11 middleware
cp /path/to/libeToken.so pkcs11/

# 5. Place trust certificates
cp /path/to/ca-bundle.crt trust/

# 6. Start (builds images locally)
docker compose up -d

# 7. Verify
docker compose ps
curl -k https://localhost/api/v1/signing-jobs/health
```

### Production (Docker Hub images)

```bash
# 1. Clone deployment files
git clone <repo> sealforge
cd sealforge

# 2. Prepare environment and secrets (same as above)

# 3. Set desired image tag (optional — defaults to v1.0.0-beta.2)
export SEALFORGE_IMAGE_TAG=v1.0.0

# 4. Start using pre-built Docker Hub images
docker compose -f docker-compose.prod.yml up -d

# 5. Verify
docker compose -f docker-compose.prod.yml ps
curl -k https://localhost/api/v1/signing-jobs/health
```

Available image tags on Docker Hub:

| Image | Docker Hub repository |
|-------|-----------------------|
| `sealforge-web` | `docker.io/semihkiroglu/sealforge:web-*` |
| `sealforge-worker-jsign` | `docker.io/semihkiroglu/sealforge:worker-jsign-*` |

The image tag is configurable via the `SEALFORGE_IMAGE_TAG` environment variable (default: `v1.0.0-beta.2`).

Example overriding the tag:

```bash
SEALFORGE_IMAGE_TAG=v2.0.0 \
docker compose -f docker-compose.prod.yml up -d
```

## Worker-Only Mounts

The following mounts are defined **only** on the `sealforge-worker-jsign` service:

| Host path | Container path | Mode | Purpose |
|-----------|---------------|------|---------|
| `./secrets/token_pin` | `/run/secrets/token_pin` | `ro` | Token PIN |
| `./pkcs11/` | `/usr/lib/pkcs11/` | `ro` | PKCS#11 vendor middleware |
| `./trust/` | `/etc/ssl/certs/sealforge/` | `ro` | Trust CA certificates |
| `artifacts:/var/lib/sealforge/artifacts` | — | `rw` | Artifact storage volume |

## Privileged Mode

**Privileged mode is not the default** and should be avoided. Some USB token devices may require it. If necessary:

```yaml
sealforge-worker-jsign:
  # ... other config ...
  privileged: true   # last resort — prefer device mapping
```

Documented as a warning in the health dashboard when detected.

## Important Notes

- The web container **must not** mount the PIN file, PKCS#11 module, or Jsign.
- The worker exposes **no public ports**.
- The reverse proxy is the only public-facing service.
- Upload size is configured via `SEALFORGE_MAX_UPLOAD_SIZE` (default `1024m`, hard cap `4096m`). Invalid or over-cap values cause the web container to exit on startup. The Nginx reverse proxy is pre-configured with a matching limit (`client_max_body_size 1029m` — 1024m + 5 MiB overhead for multipart headers).
- SafeNet/Thales middleware is not bundled — deployers mount it.
- Jsign is bundled in the worker image with version pinning.
- Docker Hub images are published via the `Publish Docker Hub images` GitHub Actions workflow. See `.github/workflows/docker-hub-publish.yml` for details.
- GitHub Actions secrets required for publishing: `DOCKERHUB_USERNAME`, `DOCKERHUB_TOKEN`.
