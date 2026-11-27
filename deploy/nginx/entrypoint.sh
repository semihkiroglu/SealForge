#!/bin/sh
# SealForge Nginx Entrypoint
#
# HTTPS is mandatory. The managed TLS store is the single source of the active
# certificate: a supplied PEM pair, a one-time import of an existing legacy
# pair, or a self-signed certificate generated for a brand-new deployment.
# The store helper validates the pair, this script copies it to tmpfs, injects
# public-only metadata headers, renders the config and starts nginx.
#
# Environment variables:
#   SEALFORGE_PUBLIC_URL        — public-facing URL (default https://sealforge.example.com)
#   SEALFORGE_MAX_UPLOAD_SIZE   — max upload size in MiB (default 1024)
#   SEALFORGE_CERT_DIR          — managed certificate store (default /var/lib/sealforge/nginx-certs)
#   SEALFORGE_TLS_CERT_FILE     — legacy import source, used only on first start
#   SEALFORGE_TLS_KEY_FILE      — legacy import source, used only on first start

set -e

# ── Defaults ────────────────────────────────────────────────────────────────
SEALFORGE_PUBLIC_URL="${SEALFORGE_PUBLIC_URL:-https://sealforge.example.com}"
SEALFORGE_MAX_UPLOAD_SIZE="${SEALFORGE_MAX_UPLOAD_SIZE:-1024}"
TLS_STORE_DIR="${SEALFORGE_CERT_DIR:-/var/lib/sealforge/nginx-certs}"
TLS_HELPER="/usr/local/bin/sealforge-tls.sh"
export SEALFORGE_PUBLIC_URL
export SEALFORGE_CERT_DIR="$TLS_STORE_DIR"

# Compute derived values
PUBLIC_URL_HOST_RAW=$(echo "$SEALFORGE_PUBLIC_URL" | sed -E 's|^[a-zA-Z][a-zA-Z0-9+.-]*://||')
case "$PUBLIC_URL_HOST_RAW" in
    \[*\]*) PUBLIC_URL_HOST=$(echo "$PUBLIC_URL_HOST_RAW" | sed -E 's|^\[([^]]+)\].*|\1|') ;;
    *) PUBLIC_URL_HOST=$(echo "$PUBLIC_URL_HOST_RAW" | sed -E 's|[:/].*$||') ;;
esac
CLIENT_MAX_BODY_SIZE="$((SEALFORGE_MAX_UPLOAD_SIZE + 5))m"

echo "=== SealForge Nginx Entrypoint ==="
echo "Public URL:   $SEALFORGE_PUBLIC_URL"
echo "Public host:  $PUBLIC_URL_HOST"
echo "TLS store:    $TLS_STORE_DIR"

# ── Managed certificate store ──────────────────────────────────────────────
# The helper is fail-closed: it validates an existing pair, imports a legacy
# pair only when the store was never initialized, and generates a self-signed
# certificate only for a genuinely empty store.

if ! "$TLS_HELPER" ensure; then
    echo "FATAL: TLS certificate validation failed. Use the TUI 'TLS certificate'" >&2
    echo "       menu to supply a valid PEM chain and key." >&2
    exit 1
fi

SEALFORGE_TLS_CERT_FILE="$TLS_STORE_DIR/fullchain.pem"
SEALFORGE_TLS_KEY_FILE="$TLS_STORE_DIR/key.pem"

echo "Validating TLS certificate..."
if [ ! -f "$SEALFORGE_TLS_CERT_FILE" ]; then
    echo "FATAL: Certificate file $SEALFORGE_TLS_CERT_FILE does not exist" >&2
    exit 1
fi
if [ ! -f "$SEALFORGE_TLS_KEY_FILE" ]; then
    echo "FATAL: Key file $SEALFORGE_TLS_KEY_FILE does not exist" >&2
    exit 1
fi
if ! openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout 2>/dev/null; then
    echo "FATAL: Certificate file $SEALFORGE_TLS_CERT_FILE cannot be parsed" >&2
    exit 1
fi
echo "  ✓ Certificate parses as valid X.509"
echo "TLS validation complete (certificate and key checked by the store helper)."

# ── Runtime copy to tmpfs ──────────────────────────────────────────────────

RUNTIME_CERT_DIR="/run/nginx-certs"
mkdir -p "$RUNTIME_CERT_DIR"

cp "$SEALFORGE_TLS_CERT_FILE" "$RUNTIME_CERT_DIR/fullchain.pem"
cp "$SEALFORGE_TLS_KEY_FILE" "$RUNTIME_CERT_DIR/key.pem"
chmod 600 "$RUNTIME_CERT_DIR/key.pem"

echo "Certificate and key copied to $RUNTIME_CERT_DIR/"

# ── Extract header values from the certificate ────────────────────────────

echo "Extracting TLS metadata for proxy headers..."

FINGERPRINT_SHA256=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -outform DER | openssl dgst -sha256 | sed 's/^.* //')
echo "  Fingerprint-SHA256: $FINGERPRINT_SHA256"

SUBJECT_RAW=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -subject | sed 's/^subject= *//')
ISSUER_RAW=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -issuer | sed 's/^issuer= *//')
NOT_BEFORE=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -startdate | sed 's/^notBefore=//')
NOT_AFTER=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -enddate | sed 's/^notAfter=//')

# Sanitize values for safe nginx config rendering
sanitize_nginx() {
    echo "$1" | tr -d '\r' | tr '\n' ' ' | sed 's/\\/\\\\/g; s/"/\\"/g' | tr -d '\000-\037\177'
}

# Self-signed detection and the derived (never configured) TLS mode.
if [ "$ISSUER_RAW" = "$SUBJECT_RAW" ]; then
    SELF_SIGNED="true"
    SEALFORGE_TLS_MODE="self-signed"
    echo "  ✓ Certificate is self-signed"
else
    SELF_SIGNED="false"
    SEALFORGE_TLS_MODE="ca-issued"
    echo "  ✓ Certificate is issued by a CA (not self-signed)"
fi

export SEALFORGE_SERVER_NAME="${PUBLIC_URL_HOST}"
export SEALFORGE_CLIENT_MAX_BODY_SIZE="${CLIENT_MAX_BODY_SIZE}"
export SEALFORGE_TLS_FINGERPRINT_SHA256="${FINGERPRINT_SHA256}"
export SEALFORGE_TLS_SUBJECT="$(sanitize_nginx "$SUBJECT_RAW")"
export SEALFORGE_TLS_ISSUER="$(sanitize_nginx "$ISSUER_RAW")"
export SEALFORGE_TLS_NOT_BEFORE="$(sanitize_nginx "$NOT_BEFORE")"
export SEALFORGE_TLS_NOT_AFTER="$(sanitize_nginx "$NOT_AFTER")"
export SEALFORGE_TLS_SAN_MATCHES="${SAN_MATCHES:-true}"
export SEALFORGE_TLS_SELF_SIGNED="${SELF_SIGNED}"
export SEALFORGE_TLS_MODE="${SEALFORGE_TLS_MODE}"

# ── Render nginx config template ──────────────────────────────────────────

echo "Rendering nginx config from template..."

TEMPLATE_SRC="/etc/nginx/templates/default.conf.template"
CONF_DEST="/etc/nginx/conf.d/default.conf"

if [ -f "$TEMPLATE_SRC" ]; then
    envsubst '${SEALFORGE_SERVER_NAME} \
              ${SEALFORGE_CLIENT_MAX_BODY_SIZE} \
              ${SEALFORGE_TLS_FINGERPRINT_SHA256} \
              ${SEALFORGE_TLS_SUBJECT} \
              ${SEALFORGE_TLS_ISSUER} \
              ${SEALFORGE_TLS_NOT_BEFORE} \
              ${SEALFORGE_TLS_NOT_AFTER} \
              ${SEALFORGE_TLS_SAN_MATCHES} \
              ${SEALFORGE_TLS_SELF_SIGNED} \
              ${SEALFORGE_TLS_MODE}' \
        < "$TEMPLATE_SRC" > "$CONF_DEST"
    echo "Config rendered to $CONF_DEST"
else
    echo "WARNING: Template $TEMPLATE_SRC not found — using built-in nginx config"
fi

# ── Start nginx ───────────────────────────────────────────────────────────

echo "Starting nginx..."
exec nginx -g 'daemon off;'
