<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/SealForge.Web/wwwroot/brand/logo-on-dark.svg">
  <img src="src/SealForge.Web/wwwroot/brand/logo-on-light.svg" alt="SealForge" width="330">
</picture>

# Sign code, keep your keys.

[Website](https://getsealforge.com) · [Documentation](docs/README.md)

SealForge is an open-source, self-hosted code signing platform built around
PKCS#11. It provides a centralized, controlled, and auditable workflow for
signing software artifacts with operator-supplied cryptographic devices and
modules.

SealForge works with vendor-agnostic PKCS#11 providers: USB security tokens,
smart cards, hardware security modules (HSMs), and software-based PKCS#11
implementations. Private keys stay inside the configured token or provider;
SealForge manages access control, signing requests, execution, timestamping,
verification, and audit records.

## Features

* **PKCS#11-based signing** — use USB security tokens, smart cards, HSMs, or
  software-based PKCS#11 providers; private key material is never exposed.
* **Centralized authorization** — control which user or API client may use
  which registered certificate through **Signing Permissions**.
* **REST API** — submit signing jobs, track their status, and download the
  verified signed artifact.
* **Admin UI** — manage users, API clients, signing permissions,
  authentication policies, token health, jobs, and audit records.
* **Isolated signing worker** — perform signing and signature verification in
  a separate worker process through Jsign.
* **Timestamping and verification** — timestamp signed artifacts and verify
  signatures before offering them for download.
* **Auditable operations** — record signing activity and security-relevant
  administrative operations for traceability.
* **Docker Compose deployment** — run the reverse proxy, web application,
  signing worker, and PostgreSQL database as a self-contained deployment.

## Requirements

**Runtime**

* Linux host with Docker Engine and Docker Compose (x86_64 or arm64).
* A PKCS#11 provider — USB token, smart card, HSM, or software module —
  matching the host architecture.
* A code-signing certificate and its private key, available through that
  provider.
* An RFC 3161 timestamp authority and the trust material required to verify it.
* Persistent storage for PostgreSQL and signed artifacts, plus an HTTPS entry
  point.

**Development**

* [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
* Docker Engine and Docker Compose for container-backed tests and local
  deployment
* SoftHSM2 and OpenSC for a software-token fixture (optional; not a substitute
  for physical-token verification)

See [local development and debugging](docs/development.md) for setup details.

## How it works

1. A user or API client submits the artifact to be signed.
2. SealForge evaluates authentication, authorization, and the explicitly
   selected signing permission.
3. The signing worker performs the operation through the configured PKCS#11
   provider.
4. The signed artifact is timestamped and its signature is verified.
5. The verified artifact is offered for download.
6. The related activity is recorded in the audit trail.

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
* A separate signing worker
* PostgreSQL database
* Operator-supplied PKCS#11 device or module

The signing device and private keys remain under the operator's control.
SealForge does not generate, export, or store signing private keys outside
the configured PKCS#11 provider.

> **Platform support:** SealForge runs on the **Linux Docker Engine**
> (x86_64 or arm64 host — the worker image and the operator-supplied PKCS#11
> module must match the host architecture). Physical USB token hotplug
> requires a Linux host with systemd and udev. See
> [Docker Compose deployment](docs/deployment-docker-compose.md).

---

## Quick start

SealForge uses a signed-release deployment model. The installer resolves
release assets from GitHub Releases (no token is required for public
releases; `GITHUB_TOKEN` is only set for private forks/mirrors), verifies the
minisign signature of `install-manifest.sha256` before downloading the
tarball, then verifies the tarball and every regular file listed in the
manifest. The verified bundle is promoted to a root-owned,
group-non-writable path: by default
`/opt/sealforge/releases/<tarball-sha256>`. In release mode, no file in the
current working directory is trusted.

### Public image flow (planned)

The first public release will publish versioned web, worker and proxy images
with a signed release manifest. The intended install flow is:

1. Download the install script and compare its SHA-256 with the value published
   in the release register.
2. The installer verifies the signed manifest and the pinned image digests.
3. It pulls the exact image digests and starts the proxy, web application,
   worker and PostgreSQL together.
4. Complete first-run setup, enroll the token and grant a Signing Permission.

The current installer still builds from the verified release bundle, and the
production Compose override uses private arm64 image digests. Public Docker Hub
images and the digest-pinned installer path are not published yet.

### Verifying the install script

Obtain the install script's SHA-256 value from the protected release
register, independent of the download channel. Do not run the script
directly from the download stream:

```bash
EXPECTED_INSTALL_SHA256='<install.sh SHA-256 value from the protected release register>'
curl -fsSL -o install.sh https://github.com/semihkiroglu/SealForge/releases/latest/download/install.sh
printf '%s  %s\n' "$EXPECTED_INSTALL_SHA256" install.sh | sha256sum --check --strict && bash ./install.sh
```

If the hash does not match, do not run the script. In automation, keep the
same verification gate and use `bash ./install.sh --yes` as the final
command; USB support is disabled by default. Copying the downloaded file's
hash from the same download channel is not independent verification.
Details: [bootstrap trust](docs/release-signing.md).

Local source installation is for development only; it requires a clean
working tree, the expected `origin`, and an explicit commit identity:

```bash
COMMIT_SHA="$(git -C /path/to/cloned/repo rev-parse HEAD)"
bash ./install.sh --local /path/to/cloned/repo --expected-commit "$COMMIT_SHA"
```

The installer:

- Downloads GitHub Release assets through the official release URLs (no raw
  `raw.githubusercontent.com` fallback; public releases require no token)
- Performs the manifest's minisign verification before downloading the tarball
- Performs SHA-256 verification of the tarball and the full set of regular files
- Rejects path/link/device entries before extracting the tar
- Promotes into `/opt/sealforge/releases/<sha256>` with root-owned, immutable release entries
- Preflight checks (Docker, Linux, architecture, Compose)
- `.env.example` → `.env` serialization and effective Compose validation
- Interactive USB hotplug chain setup (udev + systemd + helper)
- Docker Compose startup (`--project-directory` + pinned project name)
- Root-owned `/etc/sealforge/install-state` metadata (mode 0644; no secrets)
- Health verification (fail-closed; `--allow-unhealthy` to skip)

The installer never collects or writes any PIN, password, or GitHub token to
disk. `INTERNAL_API_SECRET` and the SecretProtector key are automatically
provisioned on first start by the one-shot `sealforge-secret-init` service.

### Uninstall

The uninstaller reads the root-owned state file and uses only its verified,
SHA-pinned release root. It does not trust the current working directory and
will not run a modified hotplug installer.

Verify the uninstall script against the independent release register before
running it as well:

```bash
EXPECTED_UNINSTALL_SHA256='<uninstall.sh SHA-256 value from the protected release register>'
curl -fsSL -o uninstall.sh https://github.com/semihkiroglu/SealForge/releases/latest/download/uninstall.sh
printf '%s  %s\n' "$EXPECTED_UNINSTALL_SHA256" uninstall.sh | sha256sum --check --strict && bash ./uninstall.sh
```

If the hash does not match, do not run the commands below either. Optional
operations with the same verified uninstall script:

```bash
# By default, the root-owned deployment .env backup is kept outside the
# release root under /etc/sealforge/env-backups/<artifact-sha256>.env.bak.
# Delete this backup explicitly only when it is no longer needed:
bash ./uninstall.sh --remove-env-bak

# Remove all data volumes (destructive; prompts for confirmation unless --yes):
bash ./uninstall.sh --remove-all-data
```

### Manual (step by step)

> **Automatic application secrets:** `INTERNAL_API_SECRET` (Web→Worker
> internal API) and the SecretProtector key are provisioned on first start
> by `sealforge-secret-init`. Configure infrastructure inputs such as the
> database connection, HTTPS certificate, and host paths according to the
> deployment guide; the token and other UI settings are read only from
> PostgreSQL. The commands below are for local development from source; in
> production, use the digest-pinned images from the protected release
> register.

```bash
# 1. Prepare the environment
install -m 600 .env.example .env
# 2. .env is edited only for host-specific paths:
#    PKCS11_DIR=./pkcs11        (if a vendor module is used; read-only mount)
# The token module list, slot/certificate selection, and timestamp URL are
# managed from the Admin UI (Admin → Settings → Signing and Admin → Tokens).
# PKCS#11 module/slot/certificate and timestamp environment overrides have been removed.

# 3. Start with local source images:
docker compose -f docker-compose.yml up -d --build

# 4. Verify
docker compose ps
curl --cacert /path/to/https-ca.pem https://localhost/health

# 5. First setup: the initial setup code is printed once to the Web logs:
docker compose logs sealforge-web
```

The HTTPS address must match the certificate name; fill the `--cacert` path
with your trusted CA. For a SoftHSM test setup, follow the
[local development guide](docs/development.md) and
[test verification](docs/testing.md). A SoftHSM fixture generated on the
host is not by itself a usable token setup inside the container.

> **Note:** The PIN is never stored as a plaintext file. The administrator
> enters the PIN once on the Admin → Tokens page; WebCrypto encrypts it with
> the worker's RSA public key before any server request. For Jsign/PKCS#11,
> the worker creates a short-lived, owner-only lease under `/dev/shm` and
> deletes it after use.

---

## Signing with a hardware token

Hardware-token signing is SealForge's primary production path. For a
physical USB token, `docker-compose.usb.yml` is used; the non-root signing
worker is never privileged and receives no device mount. A network-isolated,
separate `sealforge-pcscd` sidecar receives the USB character devices
(Linux major 189) and exposes only its Unix socket to the worker.

The source-image command below is for local verification. In production, use
the production override and image digest checks from the
[deployment guide](docs/deployment-docker-compose.md).

```bash
# Linux
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build

# Token detection and hardening smoke test (does not require a PIN)
bash tests/ci/smoke-test-usb-token.sh
```

For an owner-run test that exercises the real permission-authorized API →
Worker chain end to end against a running deployment (signing, mandatory
timestamp, and independent `osslsigncode` verification), use
`tests/ci/smoke-test-physical-token.sh` — see the
[Physical token end-to-end test](docs/physical-token-smoke-test.md). The
script does not start or stop the stack and does not use a PIN.

For Linux host preparation, production override ordering, hotplug behavior,
and troubleshooting, see
[Physical USB token passthrough](docs/deployment-docker-compose.md#physical-usb-token-passthrough).

### PKCS#11 module (vendor-supplied)

SealForge is **PKCS#11-agnostic** — no vendor module is bundled, named, or
endorsed. The worker image includes OpenSC (`opensc-pkcs11.so`) as a
**discovery module**; the token identity to be registered is selected in the
Admin → Tokens interface. Physical token compatibility must be verified
separately. To use a vendor module, place the Linux `.so` file under
`./pkcs11/` (mounted into the worker at `/usr/lib/pkcs11` as **read-only**)
and add its full path inside the container (e.g.
`/usr/lib/pkcs11/<vendor-module>.so`) to the **pkcs11.modules** setting under
Admin → Settings → Signing. Admin → Tokens scans these modules together with
OpenSC and writes the registered token's module/slot/serial/manufacturer
identity, the source library, and the complete inventory of all readable
certificates into the database. There are **no** environment overrides for
module, slot, certificate, or timestamp URL; these settings are runtime
configuration records in PostgreSQL (`pkcs11.modules`,
`signing.timestamp_url`).

- **Verification:** SoftHSM is the software token used in automated tests; it
  does not prove that physical hardware works. Verify vendor module and
  hardware compatibility with the
  [physical end-to-end procedure](docs/physical-token-smoke-test.md), in a
  running API → Worker → token chain.
- **Open-source option:** [OpenSC](https://github.com/OpenSC/OpenSC) provides
  the `opensc-pkcs11.so` module, which supports many smart cards and USB
  tokens. The worker image already includes the `opensc-pkcs11` package — no
  extra configuration is needed for the default OpenSC setup. For third-party
  modules and their vendors, **no responsibility is accepted**; the link is
  provided for convenience only.
- **Commercial middleware:** compatibility depends on the operator-supplied
  module; SealForge does not bundle, name, or endorse any vendor module.

> **Module architecture:** the operator module must be a Linux shared library
> (`.so`, not a Windows `.dll`) and must match the **Docker Engine
> architecture** (x86_64 host → x86_64 `.so`; arm64 host → arm64 `.so`). The
> default OpenSC module ships with the image, so its architecture always
> matches. An incompatible module is shown on the Health page as a module
> load failure together with its cause (e.g. *wrong architecture*, *not a
> valid shared library*) — see the token card details.

---

## Documentation

- [Brand story and Cove transition (private)](https://github.com/semihkiroglu/sealforge-branding/blob/main/branding-cove/docs/identity-story.md)
- [Brand identity, artwork and corporate templates (private)](https://github.com/semihkiroglu/sealforge-branding)
- [Website publication — GitHub Pages](https://github.com/semihkiroglu/sealforge-branding/blob/main/docs/github-pages.md)

Branding sources, guides, templates and production tools are maintained in the
separate private `sealforge-branding` repository. This application retains its
committed static logo, icon and font files in `src/SealForge.Web/wwwroot/`,
including their font notices. Building or running it does not require the
branding repository or its tools.

- [Architecture](docs/architecture.md)
- [Security model](docs/security-model.md)
- [Docker Compose deployment](docs/deployment-docker-compose.md)
- [API reference](docs/api.md)
- [Signing Permissions design and contract](docs/signing-permissions-design.md)
- [Signing Permissions upgrade guide](docs/signing-permissions-upgrade.md)
- [Operations guide](docs/operations.md)
- [Local development and debugging](docs/development.md)
- [PIN protection and lifecycle](docs/pin-file-guide.md)
- [CA trust store](docs/trust-store-guide.md)
- [Physical token end-to-end test](docs/physical-token-smoke-test.md)
- [Release signing and bootstrap trust](docs/release-signing.md)
- [Changelog](CHANGELOG.md)

---

## Current scope

| Area | Capability |
|------|-----------|
| Artifact types | `.exe` `.dll` `.msi` `.nupkg` |
| Signing tool | Jsign (bundled in the worker image) |
| Key access | Registered PKCS#11 token + certificate-use permission (not selected from ENV) |
| Deployment | Docker Compose (4 long-running services + one-shot CA init; separate pcscd sidecar for physical USB access) |
| API | Submit → poll status → download (asynchronous only) |
| User UI | Jobs: submit through the New Job modal, filter and track your own jobs, and open row-level details |
| Auth | Password + TOTP MFA, LDAP realms, API keys (scoped) |
| Admin UI | Users, MFA reset, LDAP realms, API clients, Signing Permissions, jobs, audit, Tokens, health, Settings |

### Current limitations

SealForge is **single-worker, single-host** and deliberately keeps its scope
narrow:

| Area | Limitation |
|------|-----------|
| Malware scanning | Only the `NoOpScanner` placeholder — no real AV integration |
| Worker | Single worker; no multi-worker orchestration |
| Storage | Local filesystem only — no S3/Azure Blob |
| TLS | No mTLS between containers |
| MFA | TOTP only — no FIDO2/WebAuthn/passkey |
| Tokens | Single active physical token; multiple certificates and permissions per token are supported; multiple tokens are in V2 scope |
| NuGet | No extraction, inner signing, or repackaging for `.nupkg` contents |
| CI plugins | No Jenkins/GitLab/TeamCity-specific endpoints or plugins |
| SignTool | Microsoft SignTool not included (Windows-only tool; the worker runs Linux) |

### Planned

| Area | Direction |
|------|-----------|
| Malware scanning | Real AV integration behind the existing scanner interface |
| Storage | S3/Azure Blob artifact backends |
| Auth | FIDO2/WebAuthn/passkey support |
| Tokens | Multiple tokens and multiple keys per token |

---

## Security boundaries

| Component | Accesses | Must not access |
|-----------|----------|-----------------|
| `nginx` | HTTPS termination, routing | Token, PIN, PKCS#11, Jsign |
| `sealforge-web` | REST API, Admin UI, DB | Token, PIN, PKCS#11, Jsign |
| `sealforge-worker-ca-init` | Operator-approved CA input, generated CA store | Network, PIN, token, PKCS#11 |
| `sealforge-pcscd` (physical USB path) | `/dev/bus/usb`, PC/SC socket volume; trusted APDU path | Network, PIN file, PKCS#11 middleware, artifacts |
| `sealforge-worker-jsign` | Jsign, PKCS#11, encrypted PIN envelope (pin-store) and short-lived lease, artifacts, read-only PC/SC socket | USB devices, root, capabilities, public ports |
| `postgres` | Jobs, audit, users, config | Token PIN |

See the [Security model](docs/security-model.md) for details.

---

## Reporting security issues

Report suspected vulnerabilities privately to
[security@getsealforge.com](mailto:security@getsealforge.com). Do not open a
public issue for a security report. Include the affected commit or version,
reproduction steps, and impact; never include live PINs, private keys, API
keys, or production data. See the [Security model](docs/security-model.md) for
trust boundaries and assumptions.

---

## Contributing

Open an issue or contact the maintainers before non-trivial or structural
changes so scope and approach can be agreed. Keep changes focused, follow the
existing layer boundaries, and update affected callers, tests, and
documentation. Run the relevant build and test scope before handing off — see
[test verification](docs/testing.md). Never include PINs, private keys, API
keys, recovery codes, or production data in issues, commits, logs, or
screenshots.

---

## License

SealForge is licensed under the [Apache License 2.0](LICENSE).

Third-party components (e.g. Jsign, OpenSC, SoftHSM, MudBlazor, .NET,
PostgreSQL) remain under their own licenses — see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for components distributed
at runtime and [THIRD-PARTY-SBOM.md](THIRD-PARTY-SBOM.md) for the full
material list.
