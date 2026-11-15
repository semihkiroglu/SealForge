# SealForge — Self-Hosted Code Signing Infrastructure

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="branding/assets/logo-on-dark.svg">
  <img src="branding/assets/logo-on-light.svg" alt="SealForge" width="280">
</picture>

[Product website](https://semihkiroglu.github.io/sealforge-site/) · [Brand kit and usage guide](branding/README.md)

**SealForge** is an open-source, self-hosted code signing platform built
around PKCS#11. It provides a centralized, controlled, and auditable workflow
for signing software artifacts using operator-provided cryptographic devices
and modules.

SealForge works with vendor-neutral PKCS#11 providers, including USB security
tokens, smart cards, hardware security modules, and software-based PKCS#11
implementations. Private keys remain inside the configured token or provider
while SealForge manages access control, signing requests, execution,
timestamping, verification, and audit records.

## Features

* **PKCS#11-backed signing** — Use USB security tokens, smart cards, HSMs, or
  software-based PKCS#11 providers without exposing private key material.
* **Centralized authorization** — Control which users and API clients can
  access specific signing assignments and operations.
* **REST API** — Submit signing jobs, monitor their status, and download
  verified signed artifacts.
* **Administrative interface** — Manage users, API clients, signing
  assignments, authentication policies, token health, jobs, and audit records.
* **Isolated signing worker** — Execute signing and signature verification
  through Jsign in a dedicated worker process.
* **Timestamping and verification** — Timestamp signed artifacts and verify
  the resulting signatures before making them available for download.
* **Auditable operations** — Record signing activity and security-relevant
  administrative actions for traceability.
* **Docker Compose deployment** — Run the reverse proxy, web application,
  signing worker, and PostgreSQL database as a self-contained deployment.

## How It Works

1. A user or API client submits an artifact for signing.
2. SealForge evaluates authentication, authorization, and signing assignments.
3. The signing worker performs the operation through the configured PKCS#11 provider.
4. The signed artifact is timestamped and its signature is verified.
5. The verified artifact is made available for download.
6. Relevant activity is recorded in the audit trail.

```text
User / CI / API Client
          │
          ▼
      SealForge
 Authentication · Authorization · Audit
          │
          ▼
    Signing Worker
          │
          ▼
 PKCS#11 Token / HSM
          │
          ▼
 Timestamp · Verification · Download
```

## Deployment

SealForge is designed to run on infrastructure you control. A standard
deployment consists of:

* Reverse proxy
* SealForge web application and REST API
* Dedicated signing worker
* PostgreSQL database
* Operator-provided PKCS#11 device or module

The signing device and its private keys remain under the operator's control.
SealForge does not generate, export, or store private signing keys outside the
configured PKCS#11 provider.

> **Platform Support:** SealForge runs on the **Linux Docker Engine** (x86_64 or arm64 host — the worker image and any user-supplied PKCS#11 module must match the host architecture). Physical USB-token hotplug requires a Linux host with systemd and udev. See [Docker Compose Deployment](docs/deployment-docker-compose.md).

---

## Quick Start

SealForge uses a signed-release deployment model. The installer resolves
release assets from the GitHub Releases (no token required for public
releases; set `GITHUB_TOKEN` only for private forks/mirrors), verifies the
minisign signature of `install-manifest.sha256` before downloading the
tarball, then verifies the tarball and every regular file against that
manifest. The verified bundle is promoted to a root-owned, non-group-writable
path: `/opt/sealforge/releases/<tarball-sha256>` by default. No files from
the current working directory are trusted in release mode.

### Verified installer

```bash
# Download and run the installer (single command, no token required).
curl -fsSL https://github.com/semihkiroglu/SealForge/releases/latest/download/install.sh | bash

# Non-interactive (CI/automation; USB support is disabled by default):
curl -fsSL https://github.com/semihkiroglu/SealForge/releases/latest/download/install.sh | bash -s -- --yes

# Local checkout mode (development only): clean tree, expected origin and
# exact commit are mandatory.
COMMIT_SHA="$(git -C /path/to/cloned/repo rev-parse HEAD)"
bash ./install.sh --local /path/to/cloned/repo --expected-commit "$COMMIT_SHA"
```

The installer handles:
- GitHub Release asset download via official release URLs (no raw
  `raw.githubusercontent.com` fallback; public releases need no token)
- Minisign verification of the manifest before tarball download
- SHA-256 verification of the tarball and complete regular-file set
- Path/link/device rejection before tar extraction
- Promotion into `/opt/sealforge/releases/<sha256>` with root-owned immutable release inputs
- Preflight checks (Docker, Linux, architecture, Compose)
- `.env.example` → `.env` serialization with effective Compose verification
- Interactive USB hotplug chain setup (udev + systemd + helper)
- Optional env-based token configuration (slot, cert label, thumbprint)
- Docker Compose startup (`--project-directory` + pinned project name)
- Root-owned `/etc/sealforge/install-state` metadata (mode 0644; no secrets)
- Health verification (fail-closed; use `--allow-unhealthy` to bypass)

No PIN, password, or GitHub token is collected by the installer or written to
disk. `INTERNAL_API_SECRET` and the SecretProtector key are provisioned
automatically by the one-shot `sealforge-secret-init` service on first start.

### Uninstall

The uninstaller reads the root-owned state file and uses only its verified,
SHA-pinned release root. It does not trust the current working directory and
will not execute a tampered hotplug installer.

```bash
curl -fsSL https://github.com/semihkiroglu/SealForge/releases/latest/download/uninstall.sh | bash

# By default, the root-owned deployment .env backup is retained outside the
# release root at /etc/sealforge/env-backups/<artifact-sha256>.env.bak.
# Remove that backup explicitly only when it is no longer needed:
bash ./uninstall.sh --remove-env-bak

# Remove all data volumes (destructive; requires confirmation unless --yes):
bash ./uninstall.sh --remove-all-data
```

### Manual (step-by-step)

> **Zero manual secrets:** `INTERNAL_API_SECRET` (Web→worker internal API)
> and the SecretProtector key are **provisioned automatically** by
> the one-shot `sealforge-secret-init` service on first start. No `openssl`,
> no `mkdir`, no `chmod` — just `install -m 600 .env.example .env` and `up`.

```bash
# 1. Prepare environment
install -m 600 .env.example .env
# 2. Edit .env only for host-specific paths and middleware discovery:
#    PKCS11_EXTRA_LIBS=/usr/lib/pkcs11/your-vendor-module.so
#    PKCS11_DIR=./pkcs11
# Select the token, certificate and PIN later in Admin -> Tokens.

# 3. SoftHSM local dev (no hardware token):
#    a) Install on the host: sudo apt-get install softhsm2 opensc
#    b) Create a persistent test token (idempotent):
#       eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
#       # PIN is NOT stored in a file — enter it in Admin → Tokens once
docker compose -f docker-compose.yml up -d --build

# 4. Verify
docker compose ps
curl -k https://localhost/health

# 5. First-time setup: the initial setup code is printed once to the web logs:
docker logs sealforge-web 2>&1 | grep "setup code"
```

> **Note:** The PIN is never stored as a plaintext file. An administrator
> enters the PIN on the Admin → Tokens page; WebCrypto encrypts it with
> the worker's public RSA key before any server request. The worker
> materializes a short-lived owner-only lease under `/dev/shm` for
> Jsign/PKCS#11 and deletes it after use.

---

## Hardware Token Signing

Hardware-token signing is SealForge's primary production path. With a physical
USB token it uses `docker-compose.usb.yml`; the non-root signing worker is
never privileged and never receives a device mount. A dedicated,
network-isolated `sealforge-pcscd` sidecar receives USB character devices
(Linux major 189) and exposes only its Unix socket to the worker.

```bash
# Linux
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build

# Token detection and hardening smoke test (does not request the PIN)
tests/ci/smoke-test-usb-token.sh
```

For a full owner-machine smoke test that starts the stack, performs a real
signing operation with your PKCS#11 module, verifies the signature, and
tears down, run `tests/ci/smoke-test-physical-token.sh` — see
[Physical Token Smoke Test](docs/physical-token-smoke-test.md).

For Linux host preparation, production override order, hot-plug behavior,
and troubleshooting, see
[Physical USB Token Passthrough](docs/deployment-docker-compose.md#physical-usb-token-passthrough).

### PKCS#11 module (user-provided)

SealForge is **PKCS#11-agnostic** — no vendor module is bundled, named, or
endorsed. The worker image ships OpenSC (`opensc-pkcs11.so`) as the **default
module**, so most CCID-compatible tokens work with `PKCS11_MODULE` left unset.
For a vendor module, place the Linux `.so` in `./pkcs11/` and set
`PKCS11_EXTRA_LIBS=/usr/lib/pkcs11/<name>.so`. Admin -> Tokens scans this
module alongside OpenSC and persists the selected token, slot, certificate and
source library. `PKCS11_MODULE` remains an optional deployment-level override
for unattended setups; it is not needed for interactive token enrollment.

- **Tested with:** SoftHSM (development & CI) and a commercial EV code-signing
  USB token via an open-source PKCS#11 module (ARM64 proof-of-concept, real EV
  signature).
- **Open-source option:** [OpenSC](https://github.com/OpenSC/OpenSC) provides a
  PKCS#11 module (`opensc-pkcs11.so`) that supports many smart cards and USB
  tokens. The worker image already ships the `opensc-pkcs11` package — leave
  `PKCS11_MODULE` unset for default OpenSC. Set `PKCS11_MODULE` only when
  you need a vendor-supplied module override. We point to it as a
  convenience only and take **no responsibility** for third-party modules or
  their vendors.
- **Commercial middleware:** compatibility depends on the operator-supplied
  module; SealForge does not bundle, name, or endorse any vendor module.

> **Module architecture:** a user-supplied module must be a Linux shared
> object (`.so`, not a Windows `.dll`) that matches the **architecture of
> the Docker Engine** (x86_64 host → x86_64 `.so`; arm64 host → arm64 `.so`).
> The default OpenSC module ships in the image, so its architecture always
> matches. A mismatched module is detected and shown on the Health page as a
> module load failure with its cause (e.g. *wrong architecture*, *not a valid
> shared library*) — see the token card details.

---

## Documentation

- [Architecture](docs/architecture.md)
- [Security Model](docs/security-model.md)
- [Docker Compose Deployment](docs/deployment-docker-compose.md)
- [API Reference](docs/api.md)
- [Operations Guide](docs/operations.md)
- [Local Development & Debugging](docs/development.md)
- [PIN File Guide](docs/pin-file-guide.md)
- [Trust Store Guide](docs/trust-store-guide.md)
- [Physical Token Smoke Test](docs/physical-token-smoke-test.md)
- [Release Signing and Bootstrap Trust](docs/release-signing.md)
- [Changelog](CHANGELOG.md)

---

## Current Scope

| Area | Capability |
|------|-----------|
| Artifact types | `.exe` `.dll` `.msi` `.nupkg` |
| Signing tool | Jsign (bundled in worker image) |
| Key access | PKCS#11 token (thumbprint selector) |
| Deployment | Docker Compose (4 long-running services + one-shot CA init; dedicated pcscd sidecar for physical USB-token access) |
| API | Submit → poll status → download (async only) |
| Auth | Password + TOTP MFA, LDAP realms, API keys |
| Admin UI | Users, MFA reset, LDAP realms, API clients, signing assignments, jobs, audit, token review, health |

### Current Limitations

SealForge is **single-worker, single-host** and intentionally keeps scope narrow:

| Area | Limitation |
|------|-----------|
| Malware scanning | NoOpScanner placeholder only — no real AV integration |
| Worker | Single worker; no multi-worker orchestration |
| Storage | Local filesystem only — no S3/Azure Blob |
| TLS | No mTLS between containers |
| MFA | TOTP only — no FIDO2/WebAuthn/passkey |
| Tokens | Single-token; no multi-token or multi-key per job |
| NuGet | No unpack/inner-sign/repack for `.nupkg` contents |
| CI plugins | No Jenkins/GitLab/TeamCity-specific endpoints or plugins |
| SignTool | Microsoft SignTool excluded (Windows-only tooling; worker is Linux) |

### Planned

| Area | Direction |
|------|-----------|
| Malware scanning | Real AV integration behind the existing scanner interface |
| Storage | S3/Azure Blob artifact backends |
| Auth | FIDO2/WebAuthn/passkey support |
| Tokens | Multi-token and multi-key signing assignments |

---

## Security Boundaries

| Component | Accesses | Must NOT access |
|-----------|----------|----------------|
| `nginx` | HTTPS termination, routing | Token, PIN, PKCS#11, Jsign |
| `sealforge-web` | REST API, Admin UI, DB | Token, PIN, PKCS#11, Jsign |
| `sealforge-worker-ca-init` | Operator-approved CA input, generated CA store | Network, PIN, token, PKCS#11 |
| `sealforge-pcscd` (physical USB path) | `/dev/bus/usb`, PC/SC socket volume; trusted APDU path | Network, PIN file, PKCS#11 middleware, artifacts |
| `sealforge-worker-jsign` | Jsign, PKCS#11, PIN file, artifacts, read-only PC/SC socket | USB devices, root, capabilities, public ports |
| `postgres` | Jobs, audit, users, config | Token PIN |

See [Security Model](docs/security-model.md) for details.

---

## License

SealForge is licensed under the [Apache License 2.0](LICENSE).

Third-party components (e.g. Jsign, OpenSC, SoftHSM, MudBlazor, .NET, PostgreSQL)
remain under their respective licenses — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
for runtime-distributed components and [THIRD-PARTY-SBOM.md](THIRD-PARTY-SBOM.md)
for the full bill of materials.
