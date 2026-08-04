# SealForge — Internal Code Signing Gateway

**SealForge** is an internal code signing gateway built around PKCS#11: it
provides automated, auditable, hardware-backed artifact signing through any
operator-supplied PKCS#11 module — a USB security token, smart card, HSM, or
software module. With:

- **Hardware token signing** — key operations through any vendor-neutral PKCS#11 module (USB token, smart card, HSM)
- **REST API** — submit signing jobs, check status, download signed artifacts
- **Admin UI** — manage users, API clients, signing assignments, audit, and token health
- **Worker** — Jsign-based signing and verification via PKCS#11 tokens
- **Docker Compose** deployment — reverse proxy, web, worker, PostgreSQL

> **Platform Support:** SealForge runs on Linux (native) and **Windows (Docker Desktop, Linux container mode)**. See [Docker Compose Deployment](docs/deployment-docker-compose.md#windows-docker-desktop) for Windows setup instructions.

---

## Quick Start

> **Requirement:** `INTERNAL_API_SECRET` must be set in `.env` before the stack
> will start. The Web and worker containers fail closed (`${INTERNAL_API_SECRET:?}`)
> when it is missing — this is the shared secret for the Web→worker internal API
> (SEC-W1W2). Generate one with `openssl rand -base64 32`.

```bash
# 1. Prepare environment
cp .env.example .env
# 2. Edit .env — at minimum set:
#    INTERNAL_API_SECRET=$(openssl rand -base64 32)
#    PKCS11_MODULE=/usr/lib/softhsm/libsofthsm2.so   (SoftHSM dev) — or your vendor module
#    WORKER_CERT_THUMBPRINT=<thumbprint>             (optional since TOKENCFG-002; UI token selection works without it)
mkdir -p ./pkcs11 ./trust ./artifacts ./secrets

# 3. SoftHSM local dev (no hardware token):
#    a) Install: sudo apt-get install softhsm2 opensc
#    b) Create a persistent test token (idempotent):
#       eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
#       echo -n "$TOKEN_PIN" > ./secrets/token_pin && chmod 600 ./secrets/token_pin
#    c) Start with the local-dev override (legacy PIN-file fallback for SoftHSM):
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --build

# 4. Verify
docker compose ps
curl -k https://localhost/health

# 5. First-time setup: the initial setup code is printed once to the web logs:
docker logs sealforge-web 2>&1 | grep "setup code"
```

> **Note:** The production path (`docker-compose.yml` without `dev.yml`) stores
> only the browser-encrypted PIN envelope. An administrator enters the PIN on
> the Admin → Token Review page; WebCrypto encrypts it with the worker's public
> RSA key before any server request. The worker materializes a short-lived
> owner-only lease under `/dev/shm` for Jsign/PKCS#11 and deletes it after use.
> The legacy PIN-file fallback (`docker-compose.dev.yml`) is for local
> development with software tokens only — never use it in production.

---

## Hardware Token Signing

Hardware-token signing is SealForge's primary production path. With a physical
USB token it uses `docker-compose.usb.yml`; the non-root signing worker is
never privileged and never receives a device mount. A dedicated,
network-isolated `sealforge-pcscd` sidecar receives USB character devices
(Linux major 189) and exposes only its Unix socket to the worker.

```bash
# Linux, or WSL 2 after attaching the token with usbipd-win
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build

# Token detection and hardening smoke test (does not request the PIN)
tests/ci/smoke-test-usb-token.sh
```

For a full owner-machine smoke test that starts the stack, performs a real
signing operation with your PKCS#11 module, verifies the signature, and
tears down, run `tests/ci/smoke-test-physical-token.sh` — see
[Physical Token Smoke Test](docs/physical-token-smoke-test.md). On Windows
(Docker Desktop + WSL 2), the one-command PowerShell wrapper
`tests/ci/smoke-test-physical-token.ps1` performs the usbipd attach, runs
the script in WSL, and optionally detaches the token afterwards.

For Linux host preparation, Windows Docker Desktop + `usbipd-win` commands,
production override order, hot-plug behavior, and troubleshooting, see
[Physical USB Token Passthrough](docs/deployment-docker-compose.md#physical-usb-token-passthrough).

### PKCS#11 module (user-provided)

SealForge is **PKCS#11-agnostic** — no vendor module is bundled, named, or
endorsed. You supply the module (`.so` / `.dll`) and point `PKCS11_MODULE` at
it; an unset path is reported as *"module not configured"*.

- **Tested with:** SoftHSM (development & CI) and a commercial EV code-signing
  USB token via an open-source PKCS#11 module (ARM64 proof-of-concept, real EV
  signature).
- **Open-source option:** [OpenSC](https://github.com/OpenSC/OpenSC) provides a
  PKCS#11 module (`opensc-pkcs11.so`) that supports many smart cards and USB
  tokens (`apt install opensc`). We point to it as a convenience only and take
  **no responsibility** for third-party modules or their vendors.
- **Commercial middleware:** compatibility depends on the operator-supplied
  module; SealForge does not bundle, name, or endorse any vendor module.

> **Windows note:** even when SealForge runs on Windows (Docker Desktop), the
> worker is a **Linux container**, so the module must be a Linux shared object
> (`.so`, not a Windows `.dll`). The module must also match the **architecture
> of the Docker Engine** (x86_64 host → x86_64 `.so`; arm64 host → arm64 `.so`;
> Windows Docker Desktop's WSL2 backend is x86_64 on typical x64 machines).
> A mismatched module is detected and shown on the Health page as a module
> load failure with its cause (e.g. *wrong architecture*, *not a valid shared
> library*) — see the token card details.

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
- [Changelog](CHANGELOG.md)

---

## V1 Scope

| Area | Capability |
|------|-----------|
| Artifact types | `.exe` `.dll` `.msi` `.nupkg` |
| Signing tool | Jsign (bundled in worker image) |
| Key access | PKCS#11 token (thumbprint selector) |
| Deployment | Docker Compose (4 long-running services + one-shot CA init; dedicated pcscd sidecar for physical USB-token access) |
| API | Submit → poll status → download (async only) |
| Auth | Password + TOTP MFA, LDAP realms, API keys |
| Admin UI | Users, MFA reset, LDAP realms, API clients, signing assignments, jobs, audit, token review, health |

### Known V1 Limitations

SealForge V1 is **single-worker, single-host** and intentionally keeps scope narrow:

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

Placeholder — see [LICENSE](LICENSE) for details.
