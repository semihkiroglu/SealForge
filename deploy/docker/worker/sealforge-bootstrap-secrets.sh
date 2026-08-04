#!/usr/bin/env bash
#
# sealforge-bootstrap-secrets.sh — one-shot secret provisioning for SealForge.
#
# Runs as root (compose user override, cap_add CHOWN) before the Web and
# worker containers start. Creates the shared `app-secrets` volume contents on
# first boot:
#
#   Worker__InternalApiSecret   — Web<->worker internal API shared secret
#                                 (base64, 32 random bytes)
#   sealforge_protector_key     — SecretProtector AES key (32 raw bytes)
#
# Both files are created owner-only (0400) and chowned to the app UID (1654),
# matching the read-only mounts used by the non-root Web and worker
# containers. Idempotent: existing files are never touched (neither contents
# nor ownership), so restarts and stack re-creates keep the same secrets and
# a re-run never needs privileges it does not hold.
#
set -euo pipefail

SECRETS_DIR="${SECRETS_DIR:-/run/sealforge-secrets}"
APP_UID="${APP_UID:-1654}"

mkdir -p "$SECRETS_DIR"

# Web<->worker internal API secret (used as X-Sealforge-Internal header value).
# File name maps to the `Worker:InternalApiSecret` configuration key via
# AddKeyPerFile (Worker__InternalApiSecret -> Worker:InternalApiSecret).
if [ ! -s "$SECRETS_DIR/Worker__InternalApiSecret" ]; then
    umask 077
    openssl rand -base64 32 > "$SECRETS_DIR/Worker__InternalApiSecret"
    chmod 0400 "$SECRETS_DIR/Worker__InternalApiSecret"
    chown "$APP_UID:$APP_UID" "$SECRETS_DIR/Worker__InternalApiSecret"
fi

# SecretProtector key: exactly 32 raw random bytes. PEM/base64/hex are
# rejected by the app, so write raw bytes with openssl rand -out.
if [ ! -s "$SECRETS_DIR/sealforge_protector_key" ]; then
    umask 077
    openssl rand -out "$SECRETS_DIR/sealforge_protector_key" 32
    chmod 0400 "$SECRETS_DIR/sealforge_protector_key"
    chown "$APP_UID:$APP_UID" "$SECRETS_DIR/sealforge_protector_key"
fi

echo "SealForge secrets provisioned in $SECRETS_DIR (uid $APP_UID)"
