# Terminal TUI installer and manager

`sealforge-tui.sh` is an operator-facing terminal UI for a single-host Docker
Compose deployment. It installs, reconfigures, inspects and uninstalls a
SealForge stack over SSH or a local terminal.

> **Trust boundary:** the TUI does not replace the signed-release
> [`install.sh`](../install.sh) flow. It runs the source tree or release bundle
> it is started from and does not verify a signed manifest. For a
> trust-anchored production install, use the verification gate in the
> [installation alternatives](installation.md#option-2--verified-signed-release). Docker Hub
> mode pins the image digests, but the Compose files and this script still come
> from the checkout or bundle you execute.

## Requirements

- Linux on `x86_64`, `aarch64` or `arm64`.
- `bash` 4+, Docker Engine, Docker Compose 2.24.4+.
- `curl`, `openssl`, `tar`, `grep`, `sed`, `awk`, `sort`, `mktemp`.
- Root access (the script re-executes itself with `sudo` when needed).
- Optional: `whiptail` or `dialog` for full-screen menus. Without either, the
  same flow runs as plain line prompts.

The script detects Debian/Ubuntu/Mint/Pop, Fedora/RHEL/CentOS/Rocky/Alma,
Arch/Manjaro/EndeavourOS, openSUSE/SLES and Alpine. It can install Docker and
the TUI helper from the distribution repositories when they are missing. If
the distribution package is older than Compose 2.24.4, install Docker Engine
from the official Docker repository and run the TUI again.

## One-command installation

```bash
curl -fsSL https://raw.githubusercontent.com/SealForgeProject/sealforge/main/bootstrap.sh | sudo bash
```

The public bootstrap keeps the source checkout at `/opt/sealforge-tui-source`
and restores the interactive terminal before launching the TUI. The bootstrap
follows the mutable `main` branch and is **not** a signed-release verification.
See [installation alternatives](installation.md) for the verified path.

## Running from an existing checkout

```bash
# Full-screen (or plain) menu
sudo bash sealforge-tui.sh

# Choose a deployment directory
sudo bash sealforge-tui.sh --dir /opt/sealforge

# Plan and validate the flow without changing the host
bash sealforge-tui.sh --dry-run --dir /tmp/sealforge-stack

# Check Compose/ENV coverage, labels, functions and .env.example entries
bash sealforge-tui.sh --self-test
```

`--dry-run` performs the prompts and prints every planned host action without
copying files, writing `.env`, starting containers, installing packages or
starting services. It still reads Docker state for the preflight.

### Main menu

| Entry | Action |
| --- | --- |
| Install / reconfigure | First install, or re-run the wizard for an existing TUI deployment. |
| Update environment settings | Edit any deployment value and redeploy. |
| Status and health | Compose service state and the `/health` response. |
| Show logs | Tail 120 lines for one service or all services. |
| Show initial setup code | Print the one-time bootstrap code from the Web logs. |
| Restart nginx + web | Apply replaced TLS certificates without restarting the worker. |
| Sync deployment files | Copy the current Compose files, Dockerfiles and source into the deployment directory. `.env`, `certs/`, `pkcs11/` and `trust/` are never touched. |
| Uninstall / remove data | Remove containers, optionally volumes, the hotplug chain and the deployment directory. |

## Deployment inputs

The TUI writes only the following values to the deployment `.env` (mode `600`).
Everything else is provisioned automatically by `sealforge-secret-init` or
managed at runtime in the Admin UI.

| Variable | Default | Notes |
| --- | --- | --- |
| `POSTGRES_USER` | `postgres` | PostgreSQL superuser. |
| `POSTGRES_PASSWORD` | generated | Random 48-hex secret. Empty input keeps the current value. |
| `WORKER_DB_PASSWORD` | generated | Least-privilege worker role password; must match on Web and worker. |
| `APP_UID` | `1654` | Worker container UID for volume permissions. |
| `WORKER_MEM_LIMIT` | `256m` | Worker memory limit; equal memory and swap limit means no swap. |
| `PKCS11_DIR` | `./pkcs11` | Host directory mounted read-only at `/usr/lib/pkcs11`. |
| `TRUST_DIR` | `./trust` | Host CA directory imported into the worker trust store. |
| `SEALFORGE_TLS_MODE` | `local-self-signed` | `external` uses `./certs`; `local-self-signed` is for lab/demo only. |
| `SEALFORGE_PUBLIC_URL` | `https://localhost` | HTTPS URL used for SAN validation and generated links. |
| `SEALFORGE_TLS_CERT_FILE` | `/etc/nginx/certs/fullchain.pem` | Certificate path inside the nginx container. |
| `SEALFORGE_TLS_KEY_FILE` | `/etc/nginx/certs/key.pem` | Private-key path inside the nginx container. |
| `SEALFORGE_MAX_UPLOAD_SIZE` | `1024` | Upload limit in MiB, integer `1`–`4096`. The Web service receives the value with an `m` suffix. |
| `SEALFORGE_IMAGE_VERSION` | empty | Strict SemVer release tag; Docker Hub mode only. |
| `SEALFORGE_WEB_IMAGE_DIGEST` | empty | 64-character lowercase SHA-256 index digest; Docker Hub mode only. |
| `SEALFORGE_WORKER_IMAGE_DIGEST` | empty | 64-character lowercase SHA-256 index digest; Docker Hub mode only. |
| `SEALFORGE_NGINX_IMAGE_DIGEST` | empty | 64-character lowercase SHA-256 index digest; Docker Hub mode only. |

Passwords are generated with `openssl rand -hex 24` and are displayed only as
`********`. Changing `POSTGRES_USER` or `POSTGRES_PASSWORD` in `.env` after the
first start does not change the existing PostgreSQL role/database; the TUI
warns about this. The Web service reconciles the worker role password on
startup, but the PostgreSQL superuser change must be applied separately.
Changing `APP_UID` after first start may require repairing artifact volume
ownership.

### TLS

For `external` mode, place the certificate and key under
`<deployment>/certs/`. The TUI maps the basenames of
`SEALFORGE_TLS_CERT_FILE` and `SEALFORGE_TLS_KEY_FILE` into that directory and
refuses to deploy when either file is missing. It also accepts
`sealforge.crt`/`sealforge.key` as fallbacks. Replace certificates, then use
**Restart nginx + web** so nginx reloads them.

`local-self-signed` generates a certificate inside the nginx volume. Use it
only for a lab or an initial smoke test.

## Image sources and Compose overlays

The TUI always uses `docker-compose.yml` and adds:

- `docker-compose.prod.yml` when the image source is `hub`;
- `docker-compose.usb.yml` when the USB token overlay is enabled.

**Local source build** runs `docker compose build --pull` from the deployment
directory. It works on `x86_64` and `arm64`.

**Docker Hub** pulls digest-pinned images. It requires a strict SemVer tag and
all three image index digests from the protected release register. The manifest
must publish the host architecture: `linux/amd64` is the primary target and
`linux/arm64` is the alternative. The current protected register contains
arm64 manifests only, so an amd64 deployment fails the image preflight until an
amd64 manifest is published and registered. The TUI runs
`deploy/scripts/verify-production-images.sh` before pulling; a tag without the
three digests is never accepted. The production override fails closed when any
of these values is missing or the host platform is absent from the manifest.

The overlay order is the same as the manual deployment guide:
`docker-compose.yml`, then `docker-compose.prod.yml`, then
`docker-compose.usb.yml`.

## Directories and state

| Path | Purpose |
| --- | --- |
| `/opt/sealforge` | Default deployment directory. |
| `/opt/sealforge-tui` | Default when `/etc/sealforge/install-state` exists. Whenever that verified state exists, Compose project `sealforge` is replaced with `sealforge-tui` to avoid touching the verified deployment's containers and volumes, even with a custom `--dir`. An explicit `--dir /opt/sealforge` is refused in that case. |
| `<deployment>/.env` | Managed environment file, mode `600`, root-owned. |
| `<deployment>/.sealforge-tui-state` | Project name, image source, USB and hotplug state, mode `600`. No secrets. |
| `/etc/sealforge/env-backups/` | Uninstall-time `.env` backups, mode `700` directory, mode `600` files. |

The deployment directory must be absolute, must differ from the source
checkout, must not be inside it, and must not contain it. The TUI refuses to
install or delete otherwise. Existing non-empty deployment directories are
only accepted when they contain Compose files or only `certs/`, `pkcs11/`,
`trust/`, `.env` and `.env.example`.

The TUI runs as root, so the deployment directory and its Compose files,
`.env` and state file must be root-owned and not writable by group or other.
Otherwise it refuses to continue; fix the ownership first:

```bash
chown -R root:root /opt/sealforge
chmod -R go-w /opt/sealforge
```

A user-writable deployment directory is untrusted: Compose files and the build
context are executed by the Docker daemon with root-equivalent access.

Before a first deploy, the TUI warns when the selected Compose project already
has volumes. Those volumes are reused by Docker Compose; choose another project
name under **Advanced settings** to start clean.

## Install flow

1. Preflight: Linux, architecture, Docker, Compose, required commands.
2. Image source, TLS mode, public URL, PostgreSQL user, passwords and USB
   overlay. Docker Hub mode additionally asks for the release tag and digests.
3. Optional **Advanced settings** review of all 16 values.
4. Confirmation and a review screen; secrets are never printed.
5. Deployment files copied to the deployment directory; ownership fixed and
   group write removed.
6. TLS inputs checked, `.env` written, state saved.
7. `docker compose config --quiet`, then build or pull.
8. Port 443 checked, `docker compose up -d --remove-orphans`, then up to
   120 seconds of `/health` polling.
9. Optional USB hotplug chain installation.
10. First-run summary with the setup-code command.

A failed health check keeps the deployment in place for troubleshooting; use
**Show logs** from the main menu.

### USB hotplug limitation

The shared host hotplug helper (`deploy/scripts/sealforge-hotplug-install.sh`)
is wired to the default Compose project name `sealforge`. The TUI installs the
udev/systemd chain only when all of these hold:

- the USB overlay is enabled;
- the project name is `sealforge`;
- no `/etc/sealforge/install-state` from a verified `install.sh` deployment
  exists.

In every other case the USB Compose overlay still starts the pcscd sidecar and
signing works, but replugging the token requires restarting the
`sealforge-pcscd` container manually. The TUI never overwrites or removes a
hotplug chain owned by the verified deployment. Disabling the USB overlay in a
TUI deployment offers to remove the chain the TUI installed.

## Uninstall

Uninstall first offers three data modes:

- **keep** — remove containers only;
- **db** — also remove the PostgreSQL volume;
- **all** — remove every volume labelled for this Compose project.

Data removal requires typing `DESTROY`. The `.env` is backed up before
containers are stopped. The TUI then verifies that no container with the
project label remains before removing volumes, optionally removes the
udev/systemd USB hotplug chain, and optionally deletes the deployment
directory after typing `DELETE`.

Uninstall does not remove Docker images. If `/etc/sealforge/install-state`
exists, that verified deployment belongs to `install.sh`/`uninstall.sh`; the
TUI only manages its own Compose project and never edits the verified state.

## Troubleshooting

- **Docker Hub 404 / pull denied** — the image may not be published yet, the
  tag may be prerelease-only, or the manifest may not include the host
  architecture. The current register is arm64-only; use the local source build
  on amd64 until an amd64 manifest is registered. Verify the protected register
  first.
- **Port 443 is in use** — stop the Compose project printed by the error, or
  use another host. The TUI does not remap the HTTPS port.
- **`docker compose config` fails** — Docker Hub mode requires the tag and all
  three digests; production Compose also requires non-empty database
  credentials.
- **Health does not pass** — inspect Web, nginx and postgres logs; the stack
  is left running. A self-signed certificate still requires `-k` or the
  generated CA for manual curl checks.
- **No full-screen UI** — install `whiptail` (Debian/Ubuntu) or `dialog`
  (Alpine), or continue with plain prompts.
- **Compose is too old** — the distribution package must provide Compose
  2.24.4+ for the `!reset` merge tag used by the production override.

## Automated checks

```bash
bash tests/ci/verify-tui-contracts.sh
```

The script checks shell syntax, runs `--self-test`, and exercises both local
and Docker Hub dry-run flows in a temporary directory. It does not contact
Docker Hub or change the host.
