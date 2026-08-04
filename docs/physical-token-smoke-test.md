# Physical Token Smoke Test

The owner-machine smoke test for a real USB security token with a
**user-provided PKCS#11 module**. SealForge is PKCS#11-agnostic: the module
(`.so` / `.dll`) is supplied by the operator through the `./pkcs11` mount and
`PKCS11_MODULE`, and no vendor name is hardcoded anywhere in the test.

Run this **once per machine** (Linux Docker Engine and Windows Docker Desktop
with WSL 2) with the production token attached, after the UI work wraps.
Repository CI validates the Compose model and pcscd boundary without a
token; this script is the physical acceptance gate.

> **Assumed USB model (P0-2):** `device_cgroup_rules` + `sealforge-pcscd`
> sidecar (merged on main as `5f3507b`). No service is privileged; the
> signing worker runs as UID 1654 with no device mapping. If you are on an
> older branch that still uses the privileged USB override, this test does
> not apply.

## What the script does

1. Verifies host prerequisites (Docker Engine, Compose 2.24.4+, `PKCS11_MODULE`,
   module file, PIN file, sample file).
2. Verifies host USB visibility (`lsusb`; on Windows the usbipd-win
   prerequisite is documented and the check skips gracefully when `lsusb`
   is absent).
3. Starts the stack with the USB override:
   `docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build`.
4. Verifies the SEC-REVIEW hardening contract: the worker is non-privileged,
   drops ALL capabilities, and runs as **UID 1654** (`docker exec id -u`).
5. Waits (up to 120s) for the worker status API
   (`/api/v1/token-status`, port 8081, internal) to report
   `"tokenDetected": true` / `"status": "Detected"`.
6. Performs a **real signing operation** with the user-provided module
   (Jsign, `--storepass file:` — the PIN is never asked for or printed).
7. Verifies the signature with `osslsigncode` (extract-signature → cert →
   `verify -CAfile`).
8. Prints a PASS/FAIL table and tears the stack down (`docker compose down`;
   `--keep-running` keeps it up).

## Prerequisites

- Docker 24+ and Docker Compose 2.24.4+ (`!reset` merge tags are used).
- The physical USB token, attached to the host (Linux) or attached to WSL 2
  (Windows, usbipd-win).
- The user's PKCS#11 module — a Linux `.so` matching the **worker container
  architecture** (see below).
- `secrets/token_pin` — the token PIN, owner-only readable:
  `echo -n '<pin>' > secrets/token_pin && chown 1654:1654 secrets/token_pin && chmod 0400 secrets/token_pin`.
  The PIN file is mounted read-only into the worker; the script and Jsign
  only reference it through `file:` syntax.

> **Dev override required:** the worker reads the plaintext PIN file only when
> the legacy fallback is enabled (`Worker__AllowLegacyPinSecretFallback=true`,
> set by `docker-compose.dev.yml`). Without the override the worker uses the
> browser-encrypted PIN store (PIN-001) and the file is ignored. The smoke
> test therefore must run with the dev override:
> `docker compose -f docker-compose.yml -f docker-compose.dev.yml -f docker-compose.usb.yml up -d --build`.

### Module architecture

The module runs inside the worker container. Its architecture must match the
container, not necessarily your host:

```bash
# After the stack is up, check the worker architecture:
docker compose exec sealforge-worker-jsign uname -m
```

Place the module at `./pkcs11/<name>.so` and set:

```env
# .env
PKCS11_MODULE=/usr/lib/pkcs11/<name>.so
# WORKER_CERT_THUMBPRINT=<thumbprint>   # worker maps it to the token CKA_LABEL
# WORKER_CERT_LABEL=<label>               # optional explicit certificate label
# PKCS11_CONFIG=/usr/lib/pkcs11/pkcs11.cfg # optional SunPKCS11 config file
# WORKER_TIMESTAMP_URL=                 # empty for the smoke test is fine
```

The worker always passes the certificate's PKCS#11 `CKA_LABEL` as Jsign's
`--alias`. If `WORKER_CERT_THUMBPRINT` is set, the worker reads certificate
objects and maps the matching SHA-1 thumbprint to that label. Set
`WORKER_CERT_LABEL` when the token does not allow certificate-value reads.
The smoke script accepts `JSIGN_ALIAS=<label>` as an explicit one-run override;
otherwise it discovers the first certificate label with `pkcs11-tool`.

## Linux (Docker Engine)

```bash
# 1. Attach the token and confirm the host sees it:
lsusb

# 2. Configure .env and place the module + PIN (see Prerequisites).
#    If the host's own pcscd has claimed the reader, stop it for the test:
sudo systemctl stop pcscd.socket pcscd.service

# 3. Run the smoke test from the repository/deployment root:
bash tests/ci/smoke-test-physical-token.sh

# 4. Restore the host pcscd when SealForge no longer owns the reader:
sudo systemctl start pcscd.socket pcscd.service
```

The script does not need `--prod` for a local build. For production images
add `--prod` (applies `docker-compose.prod.yml`). Use `--keep-running` to
inspect the running stack afterwards, or `--no-build` to reuse existing
images.

## Windows (Docker Desktop, WSL 2 backend)

Run everything inside the Docker-integrated WSL 2 distribution (ext4
checkout — NTFS bind mounts do not preserve the UID/mode contract). Use the
same Linux commands for `secrets/token_pin`, `pkcs11/`, and `.env`.

### One command (recommended)

`tests/ci/smoke-test-physical-token.ps1` is a PowerShell wrapper that finds
the token, attaches it to WSL 2, runs the bash script, and (optionally)
returns the token to Windows:

```powershell
# One-time setup (elevated PowerShell):
winget install --interactive --exact dorssel.usbipd-win
usbipd list
usbipd bind --busid <BUSID>          # one-time per device

# Every run (no elevation needed):
powershell -ExecutionPolicy Bypass -File tests\ci\smoke-test-physical-token.ps1 -DetachAfter

# With explicit bus id and extra script arguments:
powershell -ExecutionPolicy Bypass -File tests\ci\smoke-test-physical-token.ps1 -BusId 2-1 -ScriptArgs "--keep-running"
```

The wrapper auto-selects the single "Not attached" USB device; pass `-BusId`
when several devices are present. `-SkipAttach` skips the attach step when
the token is already attached to WSL; `-WslDistro` and `-RepoPath` override
the defaults (`Ubuntu`, `~/Projects/SealForge`).

### Manual flow (what the wrapper does step by step)

```powershell
# Elevated PowerShell — one-time install + bind:
winget install --interactive --exact dorssel.usbipd-win
usbipd list
usbipd bind --busid <BUSID>          # one-time

# PowerShell (no elevation) — after every reboot / physical detach:
usbipd attach --wsl --busid <BUSID>
usbipd list                          # should show "Attached"
```

```bash
# Inside the WSL 2 distribution that has Docker Desktop integration:
wsl -d Ubuntu
cd /home/<user>/sealforge
lsusb                              # the token must be visible here
test -d /dev/bus/usb
bash tests/ci/smoke-test-physical-token.sh
```

To return the token to Windows: `usbipd detach --busid <BUSID>`.

## What PASS looks like

```
== Step 5: Waiting for worker token status ==
PASS  worker reports a detected token (label: ..., serial: ...)
== Step 6: Signing sample file with the user-provided module ==
PASS  sample file copied into the worker (...)
PASS  token slot identified from pkcs11-tool (slot 0)
Running in worker: jsign --keystore ... --storetype PKCS11 --alias *** --storepass file:***
PASS  Jsign signed the sample file through the user-provided PKCS#11 module
== Step 7: Signature verification (osslsigncode) ==
PASS  osslsigncode verified the signature (cryptographic integrity + digest match)
...
Pass: N   Fail: 0   Warn: 0
Physical token smoke test: PASS.
```

The stack is torn down automatically on PASS and FAIL (`--keep-running`
disables this).

## What to do on FAIL

**"worker never reported a detected token within 120s"** — the worker could
not load the module or no token is present:

- Check `docker compose -f docker-compose.yml -f docker-compose.usb.yml ps`
  and the pcscd sidecar: `... logs --tail 100 sealforge-pcscd`. The health
  check requires `/run/pcscd/pcscd.comm`.
- Check the reader: `... exec sealforge-worker-jsign opensc-tool --list-readers`.
  If no reader is listed: `libccid` missing, host pcscd is holding the
  reader (`LIBUSB_ERROR_BUSY`), or the token is not attached (`lsusb` /
  `usbipd attach --wsl` again).
- Check the module: `PKCS11_MODULE` path inside the container, **module
  architecture** (must match the worker's `uname -m`), and dependencies:
  `ldd ./pkcs11/<name>.so`. A Windows `.dll` cannot be loaded by the Linux
  container. Do not copy the module into a wrong-named file — the container
  path must match `PKCS11_MODULE` exactly.

**Jsign signing fails ("Couldn't sign ...")**:

- PIN file permissions: `ls -la secrets/token_pin` must be `-r--------` owned
  by UID 1654. The worker rejects PIN files with group/other read bits.
  Recreate with `echo -n` (no trailing newline).
- Alias: if the certificate is not selected, set `JSIGN_ALIAS` to the
  certificate label on the token
  (`pkcs11-tool --module <module> --list-objects --type cert`), or set
  `WORKER_CERT_LABEL` when the token hides certificate values. A configured
  `WORKER_CERT_THUMBPRINT` is resolved to the label by the worker.
- `slotListIndex is 0 but token only has 0 slots`: the module loaded but no
  reader/token is visible to pcscd — see the first bullet.
- Timestamp: the smoke test runs without a timestamp URL unless
  `WORKER_TIMESTAMP_URL` is set. Production signing requires a reachable TSA
  (`Worker__TimestampUrl`); the worker treats timestamping as mandatory.

**Signature verification fails**: re-run the stack with `--keep-running`
and inspect the signed artifact manually:
`docker compose ... exec sealforge-worker-jsign osslsigncode verify -CAfile <cert.pem> input.exe`.

## Security notes

- The script never asks for, echoes, or prints the PIN. Jsign reads it from
  the mounted file via `--storepass file:/run/secrets/token_pin`.
- `privileged: true` is used by no service and is not a supported fallback.
- The signing worker runs as UID 1654, read-only rootfs, no device mapping;
  only the network-isolated `sealforge-pcscd` sidecar sees `/dev/bus/usb`.
- The signature verified here uses the signing certificate itself as trust
  anchor (integrity check). Full production chain validation is done by the
  consuming Windows/CI policy against the official roots.
