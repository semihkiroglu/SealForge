# PIN File Guide

This document describes how to create, secure, mount, and rotate the PKCS#11 token PIN file used by the SealForge worker.

## Security Boundary

The token PIN is a **worker-only secret** supplied through a read-only file mount. It must never be stored in PostgreSQL, appsettings, an environment-variable value, Web/API memory, Admin UI state, logs, audit/access records, backups, or API responses.

The signing command contains only a file reference:

```text
--storepass file:/run/secrets/token_pin
```

Jsign reads the PIN from that file. The raw PIN is not placed in the process arguments. `PlainFileSecretProvider` is registered for worker secret-provider consumers, but the current Jsign signing path reads the file directly through Jsign's `file:` mechanism.

## Create the PIN File

Do not put the PIN literal in a shell command because it may be retained in shell history or process inspection output. Create it interactively with Bash:

```bash
install -d -m 0700 secrets
umask 077
IFS= read -rsp 'Token PIN: ' TOKEN_PIN
printf '\n'
printf '%s' "$TOKEN_PIN" > secrets/token_pin
unset TOKEN_PIN
sudo chown 1654:1654 secrets/token_pin
sudo chmod 0400 secrets/token_pin
```

Write the file without a trailing newline. `PlainFileSecretProvider` removes only trailing CR/LF characters when it is used; it does not trim spaces. The signing path must not rely on that behavior because Jsign reads the file directly.

## Ownership and Permissions

The long-running worker starts directly as UID/GID `1654:1654`; trust import is
performed separately by the root-only, one-shot CA init container, which never
mounts the PIN. The bind-mounted PIN file must therefore be readable by UID
1654 and must not be group- or other-readable.

The recommended production settings are:

- owner: `1654:1654`
- mode: `0400`
- parent directory mode: `0700`

`PlainFileSecretProvider` accepts owner-only `0400` or `0600` files and rejects group/other read bits on Unix. It does not validate the numeric owner; actual readability by the worker UID is enforced by the operating system.

Verify the host file and access from the worker UID:

```bash
stat -c '%a %u:%g %n' secrets/token_pin
# Expected: 400 1654:1654 secrets/token_pin

docker compose exec -u 1654 sealforge-worker-jsign \
  test -r /run/secrets/token_pin
```

Do not print the file content during verification.

## Docker Compose Mount

The development compose file mounts the PIN only into `sealforge-worker-jsign`:

```yaml
sealforge-worker-jsign:
  volumes:
    - ${SECRETS_DIR:-./secrets}/token_pin:/run/secrets/token_pin:ro
```

`docker-compose.prod.yml` uses the fixed host path `./secrets/token_pin` with the same container path. The Web and nginx services must never mount this file.

## Configuration Paths

For `docker-compose.yml`, the short `.env` overrides have different roles:

```env
# Host directory used as the bind-mount source
SECRETS_DIR=./secrets

# Path inside the worker container passed to Jsign
PIN_FILE=/run/secrets/token_pin
```

`PIN_FILE` is **not** a host path. Changing it without also changing the compose mount target makes Jsign look in the wrong place. The compose value maps to the .NET configuration key `Worker:PinSecretFilePath` (`Worker__PinSecretFilePath` when set directly as an environment variable).

`Worker:SecretsDirectory` defaults to `/run/secrets` and configures `PlainFileSecretProvider`; it does not replace `Worker:PinSecretFilePath` for the Jsign command.

## Rotate the PIN File

Coordinate rotation with the token administrator so the token PIN and mounted file change together. Stop the worker before replacing the file:

```bash
docker compose stop sealforge-worker-jsign

umask 077
IFS= read -rsp 'New token PIN: ' TOKEN_PIN
printf '\n'
printf '%s' "$TOKEN_PIN" > secrets/token_pin.new
unset TOKEN_PIN
sudo chown 1654:1654 secrets/token_pin.new
sudo chmod 0400 secrets/token_pin.new
sudo mv secrets/token_pin.new secrets/token_pin

docker compose up -d --force-recreate sealforge-worker-jsign
```

Recreating the container guarantees that the bind mount points to the replacement file. Verify one controlled signing job after rotation.

## Security Rules

- Never pass a raw PIN with Jsign's `--storepass` option.
- Never export the PIN as an environment variable.
- Never commit the PIN file or include it in container images, archives, or database backups.
- Never expose the PIN file to the Web/API or nginx containers.
- Never collect or display the PIN in the Admin UI.
- Restrict write access to the host `secrets/` directory to deployment administrators.

## Troubleshooting

- **`permission denied` from Jsign**: verify `400 1654:1654`, then run the worker-UID readability check above.
- **PIN file not found**: inspect `docker compose config`; the mount target and `PIN_FILE`/`Worker__PinSecretFilePath` must all resolve to `/run/secrets/token_pin` unless intentionally customized together.
- **Token login or PIN error**: confirm that the file matches the token's current user PIN. Do not print either value while comparing.
- **Signing job fails during the sign stage**: inspect sanitized worker logs. An inaccessible or incorrect PIN does not normally prevent worker startup, so the job fails rather than remaining `Queued`.
