#!/usr/bin/env bash
#
# sealforge-bootstrap-secrets.sh — one-shot secret provisioning for SealForge.
#
# Runs as root (compose user override, cap_add CHOWN, FOWNER, DAC_OVERRIDE) before the Web and
# worker containers start. Creates two secret volumes on first boot:
#
#   app-secrets                 — Worker__InternalApiSecret, the Web<->worker
#                                 internal API shared secret (base64, 32 bytes).
#                                 Mounted read-only by Web and worker.
#   web-secrets                 — sealforge_protector_key, the SecretProtector
#                                 AES key (32 raw bytes). Mounted read-only by
#                                 Web only; the worker cannot decrypt DB secrets.
#
# Files are created owner-only (0400) and chowned to the app UID (1654).
# Idempotent: existing files are never touched (neither contents nor
# ownership), so restarts and stack re-creates keep the same secrets and
# a re-run never needs privileges it does not hold.
#
set -euo pipefail

SECRETS_DIR="${SECRETS_DIR:-/run/sealforge-secrets}"
WEB_SECRETS_DIR="${WEB_SECRETS_DIR:-/run/sealforge-web-secrets}"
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
# rejected by the app, so write raw bytes with openssl rand -out. An existing
# installation may still hold the key in the shared volume; move that exact
# key so already-protected rows stay readable, then remove the worker-visible
# copy.
mkdir -p "$WEB_SECRETS_DIR"
LEGACY_PROTECTOR_KEY="$SECRETS_DIR/sealforge_protector_key"
WEB_PROTECTOR_KEY="$WEB_SECRETS_DIR/sealforge_protector_key"
STAGED_PROTECTOR_KEY="$WEB_SECRETS_DIR/.sealforge_protector_key.$$"

# The key must be exactly 32 raw bytes; anything else is a hard failure, not a
# reason to generate a replacement (that would make existing rows unreadable).
require_key_size() {
    local path="$1"
    local size
    size="$(wc -c < "$path")"
    if [ "$size" -ne 32 ]; then
        echo "ERROR: SecretProtector key $path is $size bytes; exactly 32 are required." >&2
        echo "Restore the original key; generating a new one makes protected DB values unreadable." >&2
        exit 1
    fi
}

cleanup_staged_key() {
    rm -f -- "$STAGED_PROTECTOR_KEY"
}
trap cleanup_staged_key EXIT

if [ -s "$LEGACY_PROTECTOR_KEY" ] && [ -s "$WEB_PROTECTOR_KEY" ] &&
    ! cmp -s "$LEGACY_PROTECTOR_KEY" "$WEB_PROTECTOR_KEY"; then
    echo "ERROR: app-secrets and web-secrets hold different SecretProtector keys." >&2
    echo "Restore the original key into web-secrets; replacing it makes protected DB values unreadable." >&2
    exit 1
fi

if [ -s "$LEGACY_PROTECTOR_KEY" ]; then
    require_key_size "$LEGACY_PROTECTOR_KEY"
fi

if [ -e "$WEB_PROTECTOR_KEY" ]; then
    # Repair an interrupted earlier run: the file may exist without the final
    # ownership/mode if the container stopped between copy and chown.
    require_key_size "$WEB_PROTECTOR_KEY"
    chmod 0400 "$WEB_PROTECTOR_KEY"
    chown "$APP_UID:$APP_UID" "$WEB_PROTECTOR_KEY"
else
    umask 077
    if [ -s "$LEGACY_PROTECTOR_KEY" ]; then
        cp "$LEGACY_PROTECTOR_KEY" "$STAGED_PROTECTOR_KEY"
    else
        openssl rand -out "$STAGED_PROTECTOR_KEY" 32
    fi
    require_key_size "$STAGED_PROTECTOR_KEY"
    chmod 0400 "$STAGED_PROTECTOR_KEY"
    chown "$APP_UID:$APP_UID" "$STAGED_PROTECTOR_KEY"
    # Publish the fully validated file, then make the rename durable before the
    # only other copy is removed.
    sync "$STAGED_PROTECTOR_KEY"
    mv -f "$STAGED_PROTECTOR_KEY" "$WEB_PROTECTOR_KEY"
    sync "$WEB_SECRETS_DIR"
fi

if [ -e "$LEGACY_PROTECTOR_KEY" ]; then
    rm -f "$LEGACY_PROTECTOR_KEY"
    sync "$SECRETS_DIR"
fi

echo "SealForge secrets provisioned (uid $APP_UID)"
