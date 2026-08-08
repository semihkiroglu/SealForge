# SealForge Deployment — Docker Compose

## Overview

SealForge ships with a reference Docker Compose configuration for single-host deployment.
Hardware-token signing is the primary production path. For a physical USB
token, the USB override is required for physical-token deployments; the base
stack without it is intended for development and CI with a software token.

| Path | Use case |
|------|----------|
| `docker-compose.yml` (base) | Development, testing, custom builds |
| `docker-compose.prod.yml` (override) | Production — pre-built images from Docker Hub |
| `docker-compose.usb.yml` (physical-token override) | Required least-privilege USB token passthrough via a dedicated pcscd sidecar |

**Usage:**

```bash
# Development / CI with a software token (build from source)
docker compose up -d

# Local validation with a physical USB token
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d

# Production with a physical USB token (required production path)
docker compose -f docker-compose.yml -f docker-compose.prod.yml -f docker-compose.usb.yml up -d
```

## Services

| Service | Image | Public port | Purpose |
|---------|-------|-------------|---------|
| `nginx` | Build (local) / `docker.io/semihkiroglu/sealforge:nginx-*` (production) | 443 (HTTPS) | TLS termination, routing to web |
| `sealforge-web` | Build (local) / `docker.io/semihkiroglu/sealforge:web-*` (production) | none (internal) | REST API, Admin UI |
| `sealforge-worker-ca-init` | Same worker image | none; `network_mode: none` | Root-only, one-shot CA validation/import into the shared trust volume |
| `sealforge-pcscd` | Same worker image | none; `network_mode: none` | Dedicated USB/CCID resource manager; activated by the physical-token override |
| `sealforge-worker-jsign` | Build (local) / `docker.io/semihkiroglu/sealforge:worker-jsign-*` (production) | none (8081 internal only) | Non-root Jsign signing/verification and token status; accesses pcscd only through a Unix socket |
| `postgres` | postgres:16-alpine | none (internal) | Database |

## Proxy Trust Boundary

Both Compose files put the services on the dedicated `172.30.0.0/24` network. The reverse proxy uses the fixed address `172.30.0.2`, and the Web service trusts that address as its only non-loopback forwarded-header proxy. The Web service is not published directly to the host.

Nginx replaces `X-Forwarded-For` with the socket peer address (`$remote_addr`) instead of appending to a client-supplied chain. ASP.NET Core then applies the forwarded headers only when the direct peer matches the configured trusted proxy boundary. Do not add broad private-network ranges to `ForwardedHeaders:KnownNetworks` unless every address in that range is an operator-controlled proxy.

## Prerequisites

1. **Docker** 24+ and **Docker Compose** 2.24.4+ (`!reset` merge tags are used by the production and USB overrides).
2. **Physical USB security token** — required for production signing.
3. **PKCS#11 middleware** (user-provided `.so` file) — not bundled.
4. **No `.env` secrets** — `INTERNAL_API_SECRET` and the SecretProtector key
   are auto-provisioned by `sealforge-secret-init` on first start (see
   [SecretProtector Key](#secretprotector-key)).
5. **SecretProtector key** — auto-provisioned (see below).
6. **Trust certificates** — CA certificates for certificate chain building.
7. **HTTPS certificate** for the reverse proxy — see [TLS/HTTPS Configuration](#tlshttps-configuration).

> **PIN handling:** production does **not** require a PIN file. The PIN is
> entered once in the Admin → Tokens UI and stored as a browser-encrypted
> blob on the worker's `pin-store` volume. The plaintext
> `token_pin` file flow was **removed** — there is no PIN file, no `secrets/`
> mount, and no development fallback (see [PIN File Guide](pin-file-guide.md)).

### Windows (Docker Desktop)

SealForge runs on **Windows Docker Desktop** in **Linux container mode**, and the
published application images target both `linux/amd64` and `linux/arm64`.
Physical USB-token passthrough requires a separate, mandatory operator
acceptance test; multi-architecture image execution alone does not establish
this path.

**Git line endings:**

Clone the repo **before** any file operations:

```bash
git config core.autocrlf false
git clone <repo> sealforge
```

The `.gitattributes` file in the repo root ensures shell scripts, YAML, and Markdown files keep LF line endings regardless of host platform.

**Docker Desktop setup:**

1. Install [Docker Desktop for Windows](https://docs.docker.com/desktop/setup/install/windows-install/) and enable Linux-container / WSL 2 mode.
2. Enable Docker Desktop WSL integration for the distribution that owns the deployment checkout.
3. Clone under that distribution's ext4 filesystem and start Compose from its WSL shell:

```bash
cd /home/<user>/sealforge
docker compose up -d
```

> **Notes for Windows users:**
> - Native Windows `chmod` does not apply to NTFS bind mounts. The worker still
>   runs as the configured non-root UID and rejects PIN files with group/other
>   read bits. Production and physical-token deployments must use a WSL 2 ext4
>   checkout so the documented Linux ownership/mode contract is enforceable.
> - `tmpfs` mounts work in Linux container mode (used for `/run/nginx-certs`).
> - Volume paths are translated automatically by Docker Desktop — Windows paths (`C:\...`) map correctly to Linux paths inside the container.
> - Images are built as multi-arch (`linux/amd64`, `linux/arm64`) — Docker automatically selects the correct architecture for the host.
> - If you encounter permission errors on bind-mounted files inside the container, ensure Docker Desktop has file sharing enabled for your project root.

## Directory Layout

```
sealforge-deployment/
├── docker-compose.yml
├── docker-compose.prod.yml    (override — Docker Hub images)
├── docker-compose.usb.yml     (required — physical USB token sidecar)
├── .env
├── certs/
│   ├── fullchain.pem        (HTTPS certificate — production; see TLS section)
│   └── key.pem              (HTTPS certificate private key — production)
├── deploy/
│   └── nginx/
│       └── default.conf
├── pkcs11/
│   └── your-module.so       (your PKCS#11 middleware — optional)
├── trust/
│   ├── ca-bundle.crt
│   └── ...                  (additional CA certificates — optional; empty = system CAs only)
├── tests/ci/
│   └── smoke-test-usb-token.sh
└── artifacts/                (shared volume)

> Secrets (`INTERNAL_API_SECRET`, `sealforge_protector_key`) live in the
> `app-secrets` **named volume**, provisioned automatically by the one-shot
> `sealforge-secret-init` service — no `secrets/` host directory needed.
```

## Configuration

Create a `.env` file in the deployment directory:

```env
# INTERNAL_API_SECRET and the SecretProtector key are generated automatically
# by the one-shot sealforge-secret-init service on first start — no entries
# needed here (see "SecretProtector Key" below).

# PostgreSQL
POSTGRES_USER=postgres
POSTGRES_PASSWORD=change-me

# Worker: PKCS#11 HSM (production)
PKCS11_MODULE=/usr/lib/pkcs11/your-module.so   # path to your PKCS#11 module
# PKCS11_SLOT=0                              # optional slot ID; auto-detected when empty
# PKCS11_CONFIG=/usr/lib/pkcs11/pkcs11.cfg   # optional SunPKCS11 config file
# WORKER_CERT_LABEL=your-certificate-label   # optional PKCS#11 CKA_LABEL
# WORKER_CERT_THUMBPRINT=ABC123DEF456        # optional — token selection
                                              # happens in the Admin UI; thumbprint only pins
                                              # the certificate when set
WORKER_TIMESTAMP_URL=http://timestamp.digicert.com

# Worker: directory mount overrides (paths on Docker host)
# PKCS11_DIR=./pkcs11
# TRUST_DIR=./trust

# Docker Hub images (only used with docker-compose.prod.yml override)
# SEALFORGE_IMAGE_TAG=v1.0.0-beta.3
```

> **PIN in production:** the production path stores only a
> browser-encrypted PIN envelope. The operator enters the PIN once in the
> Admin → Tokens page (WebCrypto → worker's RSA public key → encrypted
> blob on the `pin-store` volume). The plaintext `token_pin` file flow was
> **removed** — no PIN file, no `secrets/` mount, no development fallback.

## Production Deployment Checklist

The production override (`docker-compose.prod.yml`) is **fail-closed on
secrets**: `POSTGRES_USER`, `POSTGRES_PASSWORD`, and `WORKER_DB_PASSWORD`
use the Compose `${VAR:?error}` syntax, so `docker compose config` aborts
with a clear error if any of them is unset or empty. The stack can never
start with the known development defaults (`postgres` / `sealforge_worker_pw`)
from `docker-compose.yml`. (`INTERNAL_API_SECRET` is no longer in this list —
it is auto-provisioned by `sealforge-secret-init`.)

Checklist before every production deploy:

1. **No secret files to generate** — `INTERNAL_API_SECRET` and the
   SecretProtector key are provisioned automatically by `sealforge-secret-init`
   on first start. For rotation/automation you may pin values before the first
   start (see [SecretProtector Key](#secretprotector-key)).
2. **Set real DB credentials in `.env`** — never the dev defaults. Generate
   strong random passwords:
   ```bash
   openssl rand -base64 24   # use for POSTGRES_PASSWORD and WORKER_DB_PASSWORD
   ```
   Both web and worker must agree on `WORKER_DB_PASSWORD` (the web creates
   the least-privilege `sealforge_worker` role on startup).
3. **Verify the merged production model** (aborts if any secret is missing):
   ```bash
   docker compose -f docker-compose.yml -f docker-compose.prod.yml config --quiet
   ```
   Expected: exit code 0 with secrets set; non-zero with a
   `required in production` interpolation error when unset/empty.
4. **Back up the `app-secrets` volume** after first start — it holds
   `INTERNAL_API_SECRET` and the SecretProtector key (see
   [SecretProtector Key](#secretprotector-key)).
5. **Place the PKCS#11 module and trust certificates** — `pkcs11/` and `trust/`
   per [Sensitive Mount Boundaries](#sensitive-mount-boundaries).
6. **HTTPS certificate** for the reverse proxy — see [TLS/HTTPS Configuration](#tlshttps-configuration).

## SecretProtector Key

The `sealforge_protector_key` file protects DB-stored secrets (MFA TOTP secrets, LDAP bind credentials, etc.).

**Automatic provisioning (default):** the one-shot `sealforge-secret-init`
service generates the key on first start into the `app-secrets` named volume
(alongside `Worker__InternalApiSecret`). The key is **exactly 32 raw random
bytes** (PEM, Base64, hex, or text formats are rejected). Both Web and worker
mount the volume read-only; only Web reads the protector key.

**Pinning / rotation (optional):** to supply your own key, create the volume
content before the first start:

```bash
# Seed the app-secrets volume with your own values (idempotent — existing
# files are never overwritten by the bootstrap)
docker run --rm -v sealforge_app-secrets:/run/sealforge-secrets \
  -e SECRETS_DIR=/run/sealforge-secrets \
  --entrypoint /bin/sh mcr.microsoft.com/dotnet/sdk:10.0 -c \
  'mkdir -p /run/sealforge-secrets && openssl rand -out /run/sealforge-secrets/sealforge_protector_key 32 && chmod 0400 /run/sealforge-secrets/sealforge_protector_key'
```

### Verification

```bash
# Confirm the key file is exactly 32 bytes inside the running web container
docker compose exec sealforge-web wc -c /run/sealforge-secrets/sealforge_protector_key
# Expected output: 32 /run/sealforge-secrets/sealforge_protector_key
```

This key is mounted into the web container only — the worker does not access
it. **Keep the `app-secrets` volume backed up** (e.g. `docker run --rm -v
sealforge_app-secrets:/src -v "$PWD":/dst alpine cp -a /src /dst/app-secrets`).
If lost, existing TOTP secrets and LDAP bind credentials become unrecoverable.

## DataProtection Key Persistence

ASP.NET DataProtection keys are stored at `/var/lib/sealforge/dataprotection-keys` inside the web container. In production, mount a persistent volume at this path to avoid the "ephemeral key" warning on restart and preserve encrypted authentication/session cookies across container restarts. The development compose file uses the container's ephemeral filesystem by default — keys regenerate on restart, which is acceptable for local/testing workflows.

## Deployment Steps

### Development / CI with a Software Token (build from source)

```bash
# 1. Clone deployment files
git clone <repo> sealforge
cd sealforge

# 2. Prepare environment
cp .env.example .env
nano .env   # configure passwords and settings (INTERNAL_API_SECRET + protector key are auto-generated)

# 3. No secret files to create — the one-shot sealforge-secret-init service
#    provisions INTERNAL_API_SECRET and sealforge_protector_key into the
#    app-secrets volume on first start. (The PIN is never a file: enter it in
#    Admin → Tokens; the worker stores the browser-encrypted blob.)

> **Windows (Docker Desktop):** Run these deployment commands from the WSL
> ext4 checkout, not PowerShell or `/mnt/c`. No secret files need to be
> created on the host — secrets are provisioned into the `app-secrets` named
> volume by the one-shot init service (containers do not alter host files).

# 4. Place PKCS#11 middleware
cp /path/to/your-module.so pkcs11/   # your PKCS#11 module

# 5. Place trust certificates (public CA material; readable by capless CA init)
cp /path/to/ca-bundle.crt trust/
chmod 0755 trust && chmod 0644 trust/*.crt

# 6. TLS mode: default is external (requires ./certs/fullchain.pem + ./certs/key.pem).
#    For local/demo/lab without production certs, set explicitly:
#    export SEALFORGE_TLS_MODE=local-self-signed
#    See TLS/HTTPS Configuration section for details.

# 7. Start (builds images locally)
docker compose up -d --build

# 8. Verify
docker compose ps
curl -k https://localhost/health
```

> Local SoftHSM development uses the same stack with no override file:
> `docker compose up -d --build`, then enter the SoftHSM token PIN once in
> Admin → Tokens. See [Local Development & Debugging](development.md)
> for the SoftHSM token setup steps.

### Production with a Physical USB Token (Docker Hub images)

```bash
# 1. Clone deployment files
git clone <repo> sealforge
cd sealforge

# 2. Prepare environment, secrets, middleware, and trust (same as above)
#    Attach the physical token using the host procedure below.

# 3. Set desired image tag (optional — defaults to v1.0.0-beta.3)
export SEALFORGE_IMAGE_TAG=v1.0.0

# 4. Start using pre-built Docker Hub images and USB-token passthrough
docker compose -f docker-compose.yml -f docker-compose.prod.yml \
  -f docker-compose.usb.yml up -d

# 5. Verify
docker compose -f docker-compose.yml -f docker-compose.prod.yml \
  -f docker-compose.usb.yml ps
tests/ci/smoke-test-usb-token.sh --prod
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
docker compose -f docker-compose.yml -f docker-compose.prod.yml \
  -f docker-compose.usb.yml up -d
```

## Sensitive Mount Boundaries

Security-sensitive resources are deliberately split across the one-shot CA
importer, the long-running non-root worker, and the dedicated pcscd sidecar:

| Resource | Service | Container path | Mode |
|----------|---------|----------------|------|
| `app-secrets` (provisioned by `sealforge-secret-init`) | web + worker | `/run/sealforge-secrets` | `ro` (init `rw`) |
| `pin-store` (encrypted PIN blob) | `sealforge-worker-jsign` only | `/var/lib/sealforge/pin` | `rw` |
| `${PKCS11_DIR:-./pkcs11}` | `sealforge-worker-jsign` only | `/usr/lib/pkcs11` | `ro` |
| `${TRUST_DIR:-./trust}` | `sealforge-worker-ca-init` only | `/etc/ssl/certs/sealforge` | `ro` |
| `ca-store` | CA init / worker | `/etc/ssl/certs` | init `rw`; worker `ro` |
| `/dev/bus/usb` | `sealforge-pcscd` only | `/dev/bus/usb` | device `rwm` |
| `pcscd-socket` | pcscd / worker | `/run/pcscd` | pcscd `rw`; worker `ro` |

The root-only `sealforge-worker-ca-init` service has no network, drops every
Linux capability, runs `/usr/local/bin/sealforge-import-trust.sh` as its actual
entrypoint, rebuilds the shared CA store, and exits. Approved certificates are
stored in the shared volume with mode `0644`. The worker then mounts that store
read-only and starts directly as UID/GID `1654:1654`; it never imports trust and
never runs as root.

Docker does not expose a portable per-container `noexec` flag for named-volume
mounts (`ro,noexec` is rejected by Docker). SealForge therefore combines a
read-only worker mount, root-owned `0644` certificate files, a read-only root
filesystem, `cap_drop: ALL`, and `no-new-privileges:true`. On Linux hosts whose
policy requires the kernel `MS_NOEXEC` flag, back `ca-store` with an
operator-managed filesystem mounted `noexec,nodev,nosuid`; this host-specific
mount cannot be made portable to Docker Desktop.

See [Trust Store Guide](trust-store-guide.md) for import, refresh, and
verification procedures.

## Physical USB Token Passthrough

### Architecture and security boundary

The user's PKCS#11 module remains mounted only in the signing worker. For
compatible CCID USB security tokens, the module uses the PC/SC client interface;
`libccid` and `pcscd` own the actual USB reader. SealForge supports any physical
token and module pair that exposes the required PKCS#11 interface, and uses this
path:

```text
USB security token
        │  /dev/bus/usb (character-device major 189 only)
        ▼
sealforge-pcscd (root UID, ALL capabilities dropped, read-only rootfs,
                  no network, no PIN, no vendor PKCS#11 module)
        │  /run/pcscd/pcscd.comm on pcscd-socket
        ▼
sealforge-worker-jsign (UID 1654, socket volume ro, cap_drop ALL,
                         read-only rootfs, no USB device mapping)
```

`docker-compose.usb.yml` maps the complete `/dev/bus/usb` directory into the
sidecar and adds `c 189:* rwm` to its device cgroup. The directory mapping keeps
new bus/device nodes visible after unplug/replug, while the wildcard minor rule
allows those newly allocated USB minors. Device cgroups are an allowlist, not a
Unix-mode bypass: a typical root-owned USB node cannot be opened read/write by
UID 1654. The dedicated sidecar therefore runs as UID 0 so normal owner bits
apply, but drops **all** capabilities; the signing worker stays non-root and has
no device mapping.

This grants the sidecar access to all USB devices visible to the Docker host,
not just the token; the compensating controls are its dedicated process, no
network namespace, no secrets, no artifacts, zero capabilities, and read-only
root filesystem.

`privileged: true` is not used by any service and is not a supported fallback.
The signing worker must never receive `/dev/bus/usb` directly.

> **Physical acceptance gate:** repository CI validates the merged Compose model,
> pcscd socket boundary, and non-root client without a token. It does not prove
> compatibility with the operator's physical token or PKCS#11 module. Before
> production, the operator must run the PIN-free smoke test below once on Linux
> Engine and once on Docker Desktop / WSL 2 with the production token attached.

### Linux host procedure

1. Confirm the engine and Compose versions:

   ```bash
   docker version
   docker compose version   # must be 2.24.4 or newer
   ```

2. Attach the token and confirm Linux created USB character-device nodes:

   ```bash
   lsusb
   test -d /dev/bus/usb
   find /dev/bus/usb -type c -print
   ```

3. Place the user's PKCS#11 module that matches the worker architecture at
   `./pkcs11/your-module.so`, then set
   `PKCS11_MODULE=/usr/lib/pkcs11/your-module.so`. It is not bundled with
   SealForge.

4. If the host's own `pcscd` has already claimed the reader, stop it for the
   duration of the container deployment (do not disable it on shared hosts):

   ```bash
   sudo systemctl stop pcscd.socket pcscd.service
   ```

5. Start the USB stack and run the PIN-free physical-token smoke test:

   ```bash
   docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build
   tests/ci/smoke-test-usb-token.sh
   ```

6. When SealForge no longer owns the reader, restore the host service if it was
   stopped:

   ```bash
   sudo systemctl start pcscd.socket pcscd.service
   ```

### Windows Docker Desktop with usbipd-win

Use Docker Desktop in Linux-container mode with the WSL 2 backend. Enable
Docker Desktop's WSL integration for the Linux distribution from which Compose
will be run. Run the Compose command **inside that WSL distribution**, so
`/dev/bus/usb` is the Linux device tree seen by Docker. The repository
checkout must also live on the WSL ext4 filesystem (e.g. `~/SealForge`), not
on a Windows drive (`/mnt/c/...`) — the USB device mapping and Compose
relative mounts are resolved from the Linux side.

1. In an elevated PowerShell window, install `usbipd-win`, identify the token,
   and bind it once:

   ```powershell
   winget install --interactive --exact dorssel.usbipd-win
   usbipd list
   usbipd bind --busid <BUSID>
   ```

2. Attach the bound device to WSL 2. This command does not require elevation
   after the one-time bind. The attach targets the *default* WSL distribution;
   if your Docker-integrated distro is not the default, name it explicitly:

   ```powershell
   usbipd attach --wsl --busid <BUSID>
   usbipd attach --wsl --distro Ubuntu --busid <BUSID>   # non-default distro
   usbipd list
   ```

   While attached, Windows cannot use the device. The bind is persistent, but
   the attach must be repeated after reboot or a physical detach.

3. Enter the Docker-integrated WSL distribution and verify the device. The
   default PKCS#11 module is OpenSC (`opensc-pkcs11.so`), already installed
   inside the worker image — leave `PKCS11_MODULE` **unset** in `.env`. Only a
   vendor-specific module needs configuration: place the `.so` in `./pkcs11/`
   and set `PKCS11_MODULE=/usr/lib/pkcs11/<vendor>.so` (see the Linux host
   procedure, step 3). A Windows `.dll` is never usable here.

   ```powershell
   wsl -d Ubuntu
   ```

   ```bash
   lsusb
   test -d /dev/bus/usb
   docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build
   tests/ci/smoke-test-usb-token.sh
   ```

4. To return the token to Windows:

   ```powershell
   usbipd detach --busid <BUSID>
   ```

The official Microsoft procedure is documented at
[Connect USB devices under WSL](https://learn.microsoft.com/windows/wsl/connect-usb).
Docker Desktop's related USB/IP model is documented at
[USB/IP support](https://docs.docker.com/desktop/features/usbip/).

### Production images

Keep the USB override last so its explicit profile reset activates pcscd, while
the production override supplies the pre-built worker image to the worker, CA
init, and pcscd services:

```bash
docker compose \
  -f docker-compose.yml \
  -f docker-compose.prod.yml \
  -f docker-compose.usb.yml \
  up -d

tests/ci/smoke-test-usb-token.sh --prod
```

`tests/ci/verify-compose-usb.py` can be run without a token to validate the
merged security contract and confirm that production services contain no local
`build` definitions.

### Hot-plug behavior

The directory-level device mapping and major-189 cgroup rule survive changing
USB minor numbers. Reattach the token at the host/WSL layer first.

**Bounded direct pcscd restart (primary):** USB reader reattachment is recovered by
restarting only the running `sealforge-pcscd` container. The host udev/systemd
helper selects exactly one running target by its pinned Compose project/service
labels and executes a direct, bounded Docker restart:

```text
timeout 5s docker --host unix:///run/docker.sock restart <pcscd-container-id>
```

This is intentionally a direct container action, not a Compose operation. It
starts pcscd again so it re-enumerates every USB bus at startup, while Docker
does not propagate `depends_on` restart behavior to the signing worker. The
worker container, its process-local key, and the PIN lease therefore remain
untouched when the worker is idle. After the restart, the helper runs the
active `--pcsc-reachability-child` probe at most twice and emits
`SEALFORGE_HOTPLUG_RESULT=verified|failed|timeout`.

The helper stays below the systemd `TimeoutStartSec=15` budget: 2 seconds for
target discovery + 5 seconds for the restart + 2 attempts at 2 seconds for
verification + 0.5 seconds of timeout grace is approximately 11.5 seconds.

**Manual recovery (without udev/systemd):** restart the pcscd container
directly, never through a dependency-propagating Compose restart:

```bash
timeout 5s docker restart sealforge-pcscd-1
```

A direct restart is the supported USB recovery mechanism because pcsc-lite's
signal-based reader path only covers serial readers; it does not rescan USB
buses in this container deployment. The pcsc-lite `2.4.1` source build remains
pinned for the worker runtime, but it does not change that signal behavior.

> **Do NOT use `docker compose restart sealforge-pcscd`.** The worker declares
> `depends_on.sealforge-pcscd.restart: true`, so a plain Compose restart
> propagates to the signing worker. In default ephemeral PIN mode, a worker
> restart discards the process-local RSA key and requires PIN re-entry. The
> helper's direct restart, or `docker compose restart --no-deps sealforge-pcscd`,
> keeps the worker untouched.

### udev/systemd hotplug installation

SealForge ships a root-owned udev rule, systemd oneshot service, and a
standalone helper script. Together they detect CCID USB-device add events and
run a bounded direct restart of exactly one running pcscd sidecar. This
eliminates the need for manual intervention after physical token reattachment
without restarting the signing worker.

**What is installed:**

| Artifact | Target path | Owner / Mode |
|----------|-------------|-------------|
| Hotplug helper | `/usr/local/libexec/sealforge/pcscd-hotplug-rescan` | `root:root 0750` |
| udev rule | `/etc/udev/rules.d/99-sealforge-token.rules` | `root:root 0644` |
| systemd unit | `/etc/systemd/system/sealforge-pcscd-hotplug.service` | `root:root 0644` |
| Project file | `/etc/sealforge/pcscd-project` | `root:root 0644` |

**Installation:**

```bash
sudo deploy/scripts/sealforge-hotplug-install.sh install
```

The installer:
- requires root privileges
- rejects symlinked target paths
- rejects a parent chain that is world-writable or not root-owned
- installs each artifact with the fixed ownership and mode shown above
- runs `udevadm control --reload-rules` and `systemctl daemon-reload`
- prints the installed paths and the initial service status

**Verification:**

```bash
systemctl status sealforge-pcscd-hotplug.service
journalctl -u sealforge-pcscd-hotplug.service --no-pager -n 20
tests/ci/verify-hotplug-contracts.sh
```

**Uninstall / rollback:**

```bash
sudo deploy/scripts/sealforge-hotplug-install.sh uninstall
```

This removes all four artifacts and reloads udev and systemd.

**Minimum pcsc-lite version:** SealForge keeps pcsc-lite 2.4.1 or later pinned
in the worker image. The source build provides the supported PC/SC runtime for
the sidecar; the direct restart re-enumerates USB readers when pcscd starts,
independently of signal-based reader handling. The Dockerfile pins both the
release tag and a SHA256 hash. Verify the runtime version:

```bash
tests/ci/verify-pcscd-version.sh
```

**USB override requirement:** physical USB deployments REQUIRE the
`docker-compose.usb.yml` override. The pcscd sidecar is profile-gated
(`profiles: [usb]` in the base compose) — it is not started without
the USB override. Always include `-f docker-compose.usb.yml` on every
Compose command for physical-token deployments.

### USB troubleshooting

- **`/dev/bus/usb` does not exist:** on Windows, repeat `usbipd attach --wsl`
  and verify with `lsusb` inside the same WSL distribution. On Linux, verify the
  host detects the device before starting Compose.
- **pcscd sidecar is unhealthy:** inspect
  `docker compose -f docker-compose.yml -f docker-compose.usb.yml logs --tail 100 sealforge-pcscd`.
  The health check requires `/run/pcscd/pcscd.comm`.
- **`LIBUSB_ERROR_BUSY`, `Resource busy`, or reader claim failure:** stop the
  host `pcscd`/smart-card service or detach the device from the other consumer.
  One USB interface cannot be claimed by two resource managers.
- **Socket exists but no reader is listed:** confirm `libccid` exists with
  `docker compose -f docker-compose.yml -f docker-compose.usb.yml exec sealforge-pcscd dpkg-query -W libccid`,
  then reattach the token and restart the sidecar.
- **Reader is visible but PKCS#11 slot enumeration fails:** verify
  `PKCS11_MODULE`, use a module build matching the container architecture, and
  inspect dependencies with `ldd ./pkcs11/your-module.so` from a compatible
  Linux environment. Do not copy a Windows DLL into the Linux container.
- **Compose reports an unknown `!reset` tag:** upgrade Docker Compose to 2.24.4
  or newer. Do not replace the tag with `privileged: true`.
- **Smoke test reports no present token:** reseat/reattach the token and rerun
  the test. The script deliberately does not use the PIN and never logs in.

### Upstream References

- [Microsoft: Connect USB devices under WSL](https://learn.microsoft.com/windows/wsl/connect-usb)
- [Docker Compose: `devices` and `device_cgroup_rules`](https://docs.docker.com/reference/compose-file/services/#devices)
- [Docker Engine: runtime privilege and Linux devices](https://docs.docker.com/engine/containers/run/#runtime-privilege-and-linux-capabilities)
- [pcsc-lite `pcscd(8)`](https://manpages.debian.org/bookworm/pcscd/pcscd.8.en.html)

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
- No vendor PKCS#11 middleware is bundled — deployers mount theirs.
- Jsign is bundled in the worker image with version pinning.
- Docker Hub images are published via the `Publish Docker Hub images` GitHub Actions workflow. See `.github/workflows/docker-hub-publish.yml` for details.
- GitHub Actions secrets required for publishing: `DOCKERHUB_USERNAME`, `DOCKERHUB_TOKEN`.
