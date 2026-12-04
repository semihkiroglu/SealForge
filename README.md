<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/SealForge.Web/wwwroot/brand/logo-on-dark.svg">
  <img src="src/SealForge.Web/wwwroot/brand/logo-on-light.svg" alt="SealForge" width="330">
</picture>

# Sign code, keep your keys.

[Website](https://getsealforge.com) · [Technical docs](docs/README.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

**SealForge** is an open-source, self-hosted code-signing platform for teams and CI/CD pipelines. It uses PKCS#11-compatible USB tokens, smart cards, HSMs, or software providers without exporting private keys. A separate signing worker handles signing, timestamping, and verification; the web UI and REST API manage permissions, jobs, and audit records.

## Quick start — interactive installer

On a **Linux x86_64 or ARM64 host**, open a terminal (or an interactive SSH session) and run:

```bash
python3 -c 'import json,urllib.request; r=json.load(urllib.request.urlopen("https://api.github.com/repos/SealForgeProject/sealforge/releases?per_page=100")); x=next(v for v in r if not v.get("draft") and v.get("published_at")); print(next(a["browser_download_url"] for a in x["assets"] if a["name"]=="bootstrap.sh"))' \
  | while IFS= read -r url; do curl -fsSL "$url"; done \
  | sudo bash
```

This selects the latest published release, verifies its signed source bundle,
and opens the **SealForge TUI** to install, configure, inspect, update, or
uninstall the Docker Compose deployment. Requires `python3`, `curl`, `sudo`,
and an interactive Linux terminal; the TUI checks Docker/Compose prerequisites
and can install supported packages. USB hotplug also requires host `systemd`
and `udev`. A bootstrap SHA-256 check is recommended; see
[installation](docs/installation.md).

**Trust note:** The bootstrap itself runs with root privileges. The downloaded
release bundle is verified against its signed manifest; independently verify
the bootstrap SHA-256 for stronger first-script provenance.

## Before you install

- Linux `x86_64` or `arm64` with Docker Engine 24+ and Docker Compose 2.24.4+.
- At least **4 GB RAM**; **8 GB or more** is recommended for large artifacts.
- The signing Worker defaults to a **1 GB** memory limit. For artifacts near the
  configured upload limit, raise `WORKER_MEM_LIMIT` (for example `2g`) and make
  sure host RAM covers the Worker, Web, PostgreSQL and the OS.
- The Worker is deliberately OOM-killed rather than swapped. Check
  `docker logs` and the host kernel log if a job stops during signing,
  timestamping or verification.

## Features

- **PKCS#11 signing:** USB tokens, smart cards, HSMs, or software modules; keys stay with the provider.
- **Certificate permissions:** explicitly authorize users or API clients to use enrolled certificates.
- **REST API and web UI:** submit jobs, track status, and download verified signed artifacts.
- **Isolated Jsign worker:** signing, timestamping, verification, and auditable operations.
- **Docker Compose:** HTTPS proxy, web app, worker, PostgreSQL, and optional USB sidecar.

Supported artifacts: `.exe`, `.dll`, `.msi`, and `.nupkg`. The worker and any external PKCS#11 library must match the Linux host architecture. See the [architecture](docs/architecture.md) and [security model](docs/security-model.md) for implementation boundaries and current limitations.

## For developers

The source is built with **.NET 10**. Docker is needed for PostgreSQL-backed integration tests and the complete release-validation suite; SoftHSM is available for development fixtures. Software-token tests do not prove compatibility with a physical token.

- [Development and debugging](docs/development.md)
- [Testing and CI](docs/testing.md)
- [REST API reference](docs/api.md)
- [Architecture](docs/architecture.md)
- [Contributing](CONTRIBUTING.md)

## Documentation

- [Installation](docs/installation.md)
- [TUI installer and management](docs/tui-installer.md)
- [Deployment details and hardware tokens](docs/deployment-docker-compose.md)
- [Operations](docs/operations.md) · [Release trust](docs/release-signing.md) · [All technical docs](docs/README.md)

For product information and user-facing guides, visit **[getsealforge.com](https://getsealforge.com)**. This repository is the developer hub.

## Security and license

Report vulnerabilities privately as described in [SECURITY.md](SECURITY.md); do not open public security issues. Licensed under [Apache 2.0](LICENSE), with [third-party notices](THIRD_PARTY_NOTICES.md) and [SBOM](THIRD-PARTY-SBOM.md).
