<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/SealForge.Web/wwwroot/brand/logo-on-dark.svg">
  <img src="src/SealForge.Web/wwwroot/brand/logo-on-light.svg" alt="SealForge" width="330">
</picture>

# Sign code, keep your keys.

[Website](https://getsealforge.com) · [Documentation](docs/README.md) ·
[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) ·
[Releases](https://github.com/SealForgeProject/sealforge/releases)

SealForge is an open-source, self-hosted code signing platform built around
PKCS#11. It provides a centralized, controlled, and auditable workflow for
signing software artifacts with operator-supplied cryptographic devices and
modules.

SealForge is vendor-agnostic across PKCS#11 providers — USB security tokens,
smart cards, hardware security modules (HSMs), and software modules. Private
keys stay inside the configured provider; SealForge manages access control,
signing requests, execution, timestamping, verification, and audit records.

## Features

* **PKCS#11-based signing** — operator-supplied tokens, smart cards, HSMs, or
  software providers; private key material is never exported.
* **Centralized authorization** — Signing Permissions bind one user or API
  client to one enrolled certificate; there is no default certificate.
* **REST API** — submit a signing job with an explicit `assignmentId`, track
  its status, download the verified artifact.
* **Admin UI** — users, API clients, Signing Permissions, authentication
  policies, token health, jobs, audit.
* **Isolated signing worker** — signing and verification run in a separate
  non-root worker through Jsign.
* **Timestamping and verification** — mandatory RFC 3161 timestamp and
  signature verification before download.
* **Auditable operations** — signing and security-relevant administrative
  actions are recorded.

## Architecture

```text
Browser / API Client → Nginx (HTTPS) → Web
                                        ├─ PostgreSQL: inventory, permissions, jobs, audit, settings
                                        ├─ Shared artifact volume
                                        └─ internal authenticated Worker API
                                             └─ PKCS#11 → Jsign → TSA → verification
```

The Web application handles authentication, UI, and the API. The Worker owns
PKCS#11 access, signing, timestamping, and verification; it publishes no port.
Both share PostgreSQL and the artifact volume, but the token PIN and signing
keys are never available to Web. See the
[architecture](docs/architecture.md) and [security model](docs/security-model.md)
documents for the full component and trust-boundary description.

## Requirements

**Runtime**

* Linux host with Docker Engine 24+ and Docker Compose 2.24.4+ (`linux/amd64`
  or `linux/arm64`).
* A PKCS#11 provider matching the host architecture, and a code-signing
  certificate whose private key stays inside that provider.
* An RFC 3161 timestamp authority and the trust material to verify it.
* Persistent storage for PostgreSQL and artifacts, plus an HTTPS entry point.

**Development**

* [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
* Docker Engine and Docker Compose for Testcontainers and local deployments
* SoftHSM2 and OpenSC for the software-token fixture (optional; not a
  substitute for physical-token verification)

## Quick start — one-click installation

SealForge deploys from signed GitHub Release assets. The installer verifies the
minisign signature of `install-manifest.sha256`, then the tarball and every
regular file listed in the manifest, and promotes the verified bundle under
`/opt/sealforge/releases/<sha256>`. No file from the current directory is
trusted.

Obtain the `install.sh` SHA-256 value from the release notes, independent of the
download channel, then verify before running:

```bash
EXPECTED_INSTALL_SHA256='<install.sh SHA-256 value from the release notes>'
curl -fsSL -o install.sh https://github.com/SealForgeProject/sealforge/releases/latest/download/install.sh
printf '%s  %s\n' "$EXPECTED_INSTALL_SHA256" install.sh | sha256sum --check --strict && bash ./install.sh
```

If the hash does not match, do not run the script. In automation, keep the same
gate and finish with `bash ./install.sh --yes` (USB support stays disabled).
Copying the hash from the same download channel is not independent
verification; see [release signing and bootstrap trust](docs/release-signing.md).

The installer checks Docker/Compose/architecture, generates `.env` from
`.env.example`, optionally installs the USB hotplug chain, starts Compose, and
verifies `/health` fail-closed. It never collects or writes a PIN, password, or
token to disk. To deploy pre-built Docker Hub images instead, follow the
digest-pinned production flow in the
[deployment guide](docs/deployment-docker-compose.md#production-deployment-checklist).

An interactive terminal installer (`sealforge-tui.sh`) covers install,
reconfigure, status, logs, TLS restart, and uninstall over SSH. It is a
management convenience over a Compose deployment and does not replace the
signed-release trust path — see the
[TUI installer guide](docs/tui-installer.md).

## Alternative — manual Docker Compose

For full control over infrastructure inputs, deploy with Compose directly:

```bash
git clone https://github.com/SealForgeProject/sealforge.git
cd sealforge
install -m 600 .env.example .env     # edit host-specific paths

# Evaluation with a software token:
docker compose -f docker-compose.yml up -d --build

# Physical USB token (adds the pcscd sidecar):
# docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build

docker compose logs sealforge-web     # prints the one-time setup code
```

Token module/slot selection and the timestamp URL are runtime settings in
PostgreSQL, managed from the Admin UI — there are no environment overrides.
Production deployments pin the release tag and all three image index digests
and run the fail-closed preflight before Compose. The complete procedure,
including TLS, PostgreSQL, secrets, USB passthrough, and PKCS#11 module
configuration, is the
[Docker Compose deployment guide](docs/deployment-docker-compose.md).

## Development

Build and test from source:

```bash
dotnet restore
dotnet build
dotnet test          # PostgreSQL-backed tests require Docker
```

Local setup, debugging, SoftHSM fixtures, and development troubleshooting are in
the [development guide](docs/development.md). Test scope and the Docker
requirement are described in [test verification](docs/testing.md).

## Scope

| Area | Capability |
|------|-----------|
| Artifact types | `.exe` `.dll` `.msi` `.nupkg` |
| Signing tool | Jsign (bundled in the worker image) |
| Key access | Registered PKCS#11 token + explicit certificate-use permission |
| Deployment | Single-host Docker Compose (4 long-running services + one-shot CA init; pcscd sidecar for physical USB access) |
| API | Submit → poll status → download (asynchronous only) |
| Auth | Password + TOTP MFA, LDAP realms, scoped API keys |

Known limitations: single worker and single host; local artifact storage only;
no mTLS between containers; TOTP only (no FIDO2/WebAuthn); one active physical
token (multiple certificates and permissions per token); no inner signing for
`.nupkg`; no CI-specific plugins.

## Documentation

End-user guides, downloads, and product information live on
[getsealforge.com](https://getsealforge.com). This repository keeps the
developer and technical references:

- [Documentation index](docs/README.md)
- [Architecture](docs/architecture.md)
- [Security model](docs/security-model.md)
- [API reference](docs/api.md)
- [Docker Compose deployment](docs/deployment-docker-compose.md)
- [Release signing and bootstrap trust](docs/release-signing.md)
- [Operations](docs/operations.md)
- [Development](docs/development.md) · [Testing](docs/testing.md)
- [Changelog](CHANGELOG.md)

## Contributing

Open an issue or contact the maintainers before non-trivial or structural
changes so scope and approach can be agreed. See
[CONTRIBUTING.md](CONTRIBUTING.md) for the process, test expectations, and
sensitive-data rules.

## Security

Report suspected vulnerabilities privately to
`security [at] getsealforge [dot] com` (replace the bracketed words when
sending). Do not open a public issue for a security report. See
[SECURITY.md](SECURITY.md) and the [security model](docs/security-model.md).

## License

SealForge is licensed under the [Apache License 2.0](LICENSE).
Third-party components remain under their own licenses — see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and
[THIRD-PARTY-SBOM.md](THIRD-PARTY-SBOM.md).
