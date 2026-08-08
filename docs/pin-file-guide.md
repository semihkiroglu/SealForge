# PIN Protection Guide

SealForge PIN handling uses browser encryption and a worker-owned encrypted
blob. The plaintext PIN-file flow was removed entirely — there is no
`token_pin` file, no `secrets/` mount, and no development fallback. The
browser-encrypted blob is the single PIN provisioning path.

## Production Flow

1. Open Admin → Tokens over HTTPS.
2. Enter the token PIN in the password-only input. The input is not bound to a
   Blazor/.NET model.
3. Browser WebCrypto imports the worker's RSA-2048 public SPKI key, encrypts the
   PIN using AES-256-GCM, and wraps the random AES key with RSA-OAEP-SHA256.
4. The Web service relays only the encrypted envelope to the worker's internal
   `/api/v1/pin/blob` endpoint.
5. The worker validates the GCM authentication tag, stores the envelope in the
   `pin-store` named volume, and never stores the PIN plaintext.

The worker keeps the RSA private key in process memory. A restart creates a new
keypair, so a blob encrypted for a previous worker process is rejected and the
PIN must be entered again. The public key contains no secret material.

## At-Rest and Lease Controls

The worker creates `/var/lib/sealforge/pin` with mode `0700` and writes the blob
as an owner-only file (`0400`) under UID/GID `1654:1654`. The blob contains only
`keyId`, `version`, `wrappedKey`, `nonce`, and authenticated `ciphertext` fields.
It is not a DTO containing a PIN value.

For PKCS#11 preflight and Jsign signing, the worker decrypts the blob transiently
in memory and materializes a short-lived owner-only lease under the configured
RAM-backed directory (production default: `/dev/shm/sealforge-leases`). The three
consumers use the same `ISecretFileLeaseProvider` contract:

- `Pkcs11KeyAccessProvider` reads the lease only while logging in to PKCS#11.
- `JsignSigningTool` passes only `file:<lease-path>` as `--storepass`.
- `HardwareTokenStatusProbe` reads only sanitized lease metadata/status.

The lease is deleted and its file bytes are overwritten during disposal. The
worker does not put a PIN into a DTO, log, audit record, command argument, DB,
environment value, or API response.

## Zeroize and Tamper Behavior

AES-GCM authentication detects ciphertext tampering. RSA-OAEP protects the
wrapped AES key and a worker key identifier prevents cross-restart blobs from
being accepted. Invalid or tampered blobs fail closed without returning plaintext.

A failed token-login path enters the existing key soft-lock behavior and calls
`ZeroizeAsync("token_pin")`. This deletes the stored encrypted blob, leaves the
hardware token untouched, and surfaces `PIN_REQUIRED_REENTRY` in the worker
status/health warnings. The administrator must enter the PIN again in Token
Review before signing can proceed.

## PC/SC Reader Rescan and Restart Semantics

The PC/SC daemon lifecycle affects PIN availability differently depending on
whether the worker is idle or actively signing, and whether a hotplug-driven
in-place rescan or a full container restart is performed.

### Idle worker, SIGUSR1 in-place rescan

When the worker has no active signing job and the hotplug helper sends
`SIGUSR1` to the pcscd sidecar, pcscd performs an in-daemon reader rescan
**without restarting**. The pcscd process, all active PC/SC client contexts,
the encrypted PIN blob, and the worker's process-local RSA key survive
unchanged. If the blob is unexpired and the keypair matches, PIN availability
is preserved. The next signing job will open a fresh PC/SC context and
authenticate normally.

This is the preferred hotplug path — no session loss, no PIN re-entry.

### Idle worker, container restart

When the pcscd container is restarted (e.g. `docker compose restart --no-deps
sealforge-pcscd`), the pcscd process terminates and restarts, invalidating
all existing PC/SC client contexts. The encrypted PIN blob and the worker's
process-local RSA key survive the restart as long as the worker container
itself is **not** restarted. PIN availability is preserved. The next signing
job will open a fresh PC/SC context against the new pcscd process and
authenticate normally.

### Active signing, pcscd restarted (container restart only)

If the pcscd container restarts while a signing operation is in progress:
- the active PC/SC client context is invalidated
- PKCS#11 preflight or Jsign signing fails
- the pipeline soft-locks key access, zeroizes the encrypted PIN blob, and
  surfaces `PIN_REQUIRED_REENTRY`
- the administrator must re-enter the PIN in Token Review before signing can
  proceed

This is fail-closed behavior: no output is released without successful
signing, timestamping, and verification.

The in-place SIGUSR1 rescan does **not** trigger any of these risks — pcscd
continues running throughout, so active PC/SC contexts remain valid.

### Ephemeral worker-key (default, `token.pin_persist=false`)

The RSA keypair that wraps the PIN AES key lives only in worker process memory.
When the worker container restarts, the new process generates a new keypair.
A previously valid encrypted blob is rejected because the old RSA private key
no longer exists. PIN re-entry is required.

The preferred hotplug rescan path (`SIGUSR1` to pcscd) does **not** restart the
worker and therefore preserves the ephemeral keypair and PIN availability.

### Persistent worker-key (`token.pin_persist=true`)

When pin persistence is enabled, the RSA keypair is stored on the `pin-store`
volume. A worker restart can decrypt existing blobs. However, an active-session
restart still fails closed as described above.

### Container restart ordering

- **Correct:** restart only the pcscd sidecar directly, or use
  `docker compose restart --no-deps sealforge-pcscd`.
- **Never use:** plain `docker compose restart sealforge-pcscd`. The worker's
  `depends_on.sealforge-pcscd.restart: true` causes Docker to cascade the
  restart to the signing worker, discarding the ephemeral key and interrupting
  any in-flight job.

For additional context, see [Deployment Guide](deployment-docker-compose.md#hot-plug-behavior)
and [Security Model](security-model.md).

```bash
docker compose exec -u 1654 sealforge-worker-jsign \
  stat -c '%a %u:%g %n' /var/lib/sealforge/pin/encrypted-pin.blob
```

Expected production blob mode is `400`, with owner UID/GID `1654:1654`. Do not
use `cat`, `strings`, debug logging, or process inspection to print the blob or
lease contents.

For a missing, tampered, cross-restart, or zeroized blob, status must report the
PIN as unavailable and the UI must require re-entry. A healthy encrypted blob
must show as ready without displaying its contents.
