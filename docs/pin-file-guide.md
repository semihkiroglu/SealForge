# PIN File Guide

This document describes how to create, secure, and mount the PKCS#11 token PIN file for SealForge.

## Overview

The token PIN is provided to the worker container via a **read-only file mount**. The PIN must never be stored in the database, appsettings, environment variables, Web/API memory, Admin UI state, logs, audit records, or API responses.

## Creating the PIN File

Create the PIN file in the `secrets/` directory of your deployment folder:

```bash
echo -n 'your-token-pin-here' > secrets/token_pin
```

> **Important**: Use `echo -n` to avoid adding a trailing newline, or use `printf '%s' 'your-pin' > secrets/token_pin`.

## File Permissions

The PIN file must be **owned by the container UID 1654** with **owner-read only** (mode `0400`). The `PlainFileSecretProvider` in the worker rejects files with group or other read permissions.

```bash
sudo chown 1654:1654 secrets/token_pin && sudo chmod 0400 secrets/token_pin
```

Verify permissions:

```bash
ls -la secrets/token_pin
# Expected: -r--------  1 1654 1654  ...
```

## Mounting in Docker Compose

The PIN file is mounted **only** on the `sealforge-worker-jsign` service:

```yaml
sealforge-worker-jsign:
  volumes:
    - ./secrets/token_pin:/run/secrets/token_pin:ro
```

The web container must **never** mount or access the PIN file.

## Worker Configuration

The worker reads the PIN file path from configuration:

```env
Worker__PinSecretFilePath=/run/secrets/token_pin
```

The `PlainFileSecretProvider` reads the file, trims trailing whitespace, and returns the PIN value for PKCS#11 authentication.

## Security Rules

- **Never** store the PIN in the database.
- **Never** pass the PIN via environment variable value.
- **Never** log the PIN.
- **Never** include the PIN in API responses.
- **Never** expose the PIN to the Web/API container.
- **Never** include the PIN in appsettings.
- The Admin UI must not collect the PIN.

## Troubleshooting

| Symptom | Cause | Resolution |
|---------|-------|------------|
| Worker log: "permission denied" | PIN file has wrong owner or group/other read permissions | `sudo chown 1654:1654 secrets/token_pin && sudo chmod 0400 secrets/token_pin` |
| Worker log: "secret file not found" | PIN file missing or wrong path | Verify `Worker__PinSecretFilePath` matches mounted path |
| Job stays `Queued` | PIN not accessible by worker | Check worker logs for PIN-related errors |
