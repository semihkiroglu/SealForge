# SealForge — Internal Code Signing Gateway

**SealForge** is an internal code signing gateway for automated, auditable, hardware-backed artifact signing. It provides:

- **REST API** — submit signing jobs, check status, download signed artifacts
- **Admin UI** — manage users, API clients, signing assignments, audit, and token health
- **Worker** — Jsign-based signing and verification via PKCS#11 tokens
- **Docker Compose** deployment — reverse proxy, web, worker, PostgreSQL

> **Platform Support:** SealForge runs on Linux (native) and **Windows (Docker Desktop, Linux container mode)**. See [Docker Compose Deployment](docs/deployment-docker-compose.md#windows-docker-desktop) for Windows setup instructions.

---

## Quick Start

```bash
# 1. Prepare environment
cp .env.example .env          # edit as needed
mkdir -p ./secrets ./pkcs11 ./trust ./artifacts

# 2. Place your PIN file (owned by container UID 1654, owner-read only)
echo -n 'your-token-pin' > ./secrets/token_pin
sudo chown 1654:1654 ./secrets/token_pin && sudo chmod 0400 ./secrets/token_pin

# 3. Place PKCS#11 middleware and trust certs
cp /path/to/your-module.so ./pkcs11/   # your PKCS#11 module
cp /path/to/trust-ca.crt ./trust/

# 4. Start
docker compose up -d

# 5. Check health
curl -s http://localhost:5000/api/v1/signing-jobs/health
```

> **Note:** The worker container requires the PKCS#11 middleware, PIN file, and trust certificates to be mounted. The web container **must not** access these.

### PKCS#11 module (user-provided)

SealForge is **PKCS#11-agnostic** — no vendor module is bundled, named, or
endorsed. You supply the module (`.so` / `.dll`) and point `PKCS11_MODULE` at
it; an unset path is reported as *"module not configured"*.

- **Tested with:** SoftHSM (development & CI test suite) and a SafeNet eToken 5110
  via the OpenSC PKCS#11 module (ARM64 proof-of-concept, real EV signature).
- **Open-source option:** [OpenSC](https://github.com/OpenSC/OpenSC) provides a
  PKCS#11 module (`opensc-pkcs11.so`) that supports many smart cards and USB
  tokens (`apt install opensc`). We point to it as a convenience only and take
  **no responsibility** for third-party modules or their vendors.
- Support for any specific commercial middleware (e.g. SafeNet/Thales SAC) is
  the vendor's domain, not ours.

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
- [PIN File Guide](docs/pin-file-guide.md)
- [Trust Store Guide](docs/trust-store-guide.md)
- [Changelog](CHANGELOG.md)

---

## V1 Scope

| Area | Capability |
|------|-----------|
| Artifact types | `.exe` `.dll` `.msi` `.nupkg` |
| Signing tool | Jsign (bundled in worker image) |
| Key access | PKCS#11 token (thumbprint selector) |
| Deployment | Docker Compose (4 containers) |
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
| `sealforge-worker-jsign` | Jsign, PKCS#11, PIN file, artifacts, internal token status API | No public ports |
| `postgres` | Jobs, audit, users, config | Token PIN |

See [Security Model](docs/security-model.md) for details.

---

## License

Placeholder — see [LICENSE](LICENSE) for details.
