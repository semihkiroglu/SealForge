# PIN Protection Guide

SealForge production PIN handling uses browser encryption and a worker-owned encrypted
blob. The legacy plaintext file flow is retained only for explicit local development.

## Production Flow

1. Open Admin → Token Review over HTTPS.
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

## Local Development Legacy Fallback

The old plaintext `secrets/token_pin` bind mount is disabled in production
Compose. To use it locally for a module that cannot yet use the encrypted UI
flow, explicitly include `docker-compose.dev.yml`:

```bash
mkdir -p ./secrets
# Create secrets/token_pin using an interactive local secret-management method.
# Set owner 1654:1654 and mode 0400; never commit this file.
docker compose \
  -f docker-compose.yml \
  -f docker-compose.dev.yml \
  up -d
```

The development override sets:

```yaml
Worker__AllowLegacyPinSecretFallback=true
Worker__PinSecretFilePath=/run/secrets/token_pin
```

This path is a compatibility escape hatch, not the production design. The
fallback provider is still behind `ISecretFileLeaseProvider`, so PKCS#11 and
Jsign consume a short-lived lease rather than independently opening the source
file.

## Verification Without Printing Secrets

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
