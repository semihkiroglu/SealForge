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
cp /path/to/your-module.so ./pkcs11/   # e.g. libeToken.so for SafeNet eToken 5110
cp /path/to/trust-ca.crt ./trust/

# 4. Start
docker compose up -d

# 5. Check health
curl -s http://localhost:5000/api/v1/signing-jobs/health
```

> **Note:** The worker container requires the PKCS#11 middleware, PIN file, and trust certificates to be mounted. The web container **must not** access these.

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
