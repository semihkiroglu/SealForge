#!/bin/sh
# SealForge Nginx Entrypoint
#
# TLS certificate validation, runtime copy, optional self-signed generation,
# config template rendering, then nginx startup.
#
# Environment variables:
#   SEALFORGE_TLS_MODE          — "external" (default) or "local-self-signed"
#   SEALFORGE_PUBLIC_URL        — public-facing URL (default https://sealforge.example.com)
#   SEALFORGE_TLS_CERT_FILE     — path to TLS certificate (default /etc/nginx/certs/fullchain.pem)
#   SEALFORGE_TLS_KEY_FILE      — path to TLS private key (default /etc/nginx/certs/key.pem)
#   SEALFORGE_MAX_UPLOAD_SIZE   — max upload size in MiB (default 1024)

set -e

# ── Defaults ────────────────────────────────────────────────────────────────
SEALFORGE_TLS_MODE="${SEALFORGE_TLS_MODE:-external}"
SEALFORGE_PUBLIC_URL="${SEALFORGE_PUBLIC_URL:-https://sealforge.example.com}"
SEALFORGE_TLS_CERT_FILE="${SEALFORGE_TLS_CERT_FILE:-/etc/nginx/certs/fullchain.pem}"
SEALFORGE_TLS_KEY_FILE="${SEALFORGE_TLS_KEY_FILE:-/etc/nginx/certs/key.pem}"
SEALFORGE_MAX_UPLOAD_SIZE="${SEALFORGE_MAX_UPLOAD_SIZE:-1024}"

# Compute derived values
PUBLIC_URL_HOST_RAW=$(echo "$SEALFORGE_PUBLIC_URL" | sed -E 's|^[a-zA-Z][a-zA-Z0-9+.-]*://||')
case "$PUBLIC_URL_HOST_RAW" in
    \[*\]*) PUBLIC_URL_HOST=$(echo "$PUBLIC_URL_HOST_RAW" | sed -E 's|^\[([^]]+)\].*|\1|') ;;
    *) PUBLIC_URL_HOST=$(echo "$PUBLIC_URL_HOST_RAW" | sed -E 's|[:/].*$||') ;;
esac
CLIENT_MAX_BODY_SIZE="$((SEALFORGE_MAX_UPLOAD_SIZE + 5))m"

echo "=== SealForge Nginx Entrypoint ==="
echo "TLS mode:     $SEALFORGE_TLS_MODE"
echo "Public URL:   $SEALFORGE_PUBLIC_URL"
echo "Public host:  $PUBLIC_URL_HOST"

# ── Mode-specific cert/key resolution ──────────────────────────────────────

case "$SEALFORGE_TLS_MODE" in
    external)
        # Primary certificate file
        if [ ! -f "$SEALFORGE_TLS_CERT_FILE" ]; then
            # Backward compat: try old default names
            if [ -f /etc/nginx/certs/sealforge.crt ]; then
                echo "Certificate not at $SEALFORGE_TLS_CERT_FILE — falling back to /etc/nginx/certs/sealforge.crt"
                SEALFORGE_TLS_CERT_FILE=/etc/nginx/certs/sealforge.crt
                SEALFORGE_TLS_KEY_FILE=/etc/nginx/certs/sealforge.key
            else
                echo "FATAL: TLS certificate not found at $SEALFORGE_TLS_CERT_FILE" >&2
                echo "       Place your certificate and key in ./certs/ (fullchain.pem + key.pem)" >&2
                exit 1
            fi
        fi
        if [ ! -f "$SEALFORGE_TLS_KEY_FILE" ]; then
            echo "FATAL: TLS key not found at $SEALFORGE_TLS_KEY_FILE" >&2
            exit 1
        fi
        # external mode must NOT generate certificates
        echo "Using externally-provided TLS certificate: $SEALFORGE_TLS_CERT_FILE"
        ;;
    local-self-signed)
        LOCAL_CERTS_DIR="/var/lib/sealforge/nginx-certs"
        mkdir -p "$LOCAL_CERTS_DIR"

        SEALFORGE_TLS_CERT_FILE="${LOCAL_CERTS_DIR}/fullchain.pem"
        SEALFORGE_TLS_KEY_FILE="${LOCAL_CERTS_DIR}/key.pem"

        if [ ! -f "$SEALFORGE_TLS_CERT_FILE" ] || [ ! -f "$SEALFORGE_TLS_KEY_FILE" ]; then
            echo "Generating self-signed certificate for $PUBLIC_URL_HOST..."
            openssl req -x509 -newkey rsa:4096 \
                -keyout "$SEALFORGE_TLS_KEY_FILE" \
                -out "$SEALFORGE_TLS_CERT_FILE" \
                -days 365 -nodes \
                -subj "/CN=$PUBLIC_URL_HOST" \
                -addext "subjectAltName=DNS:$PUBLIC_URL_HOST"
            chmod 600 "$SEALFORGE_TLS_KEY_FILE"
            echo "Self-signed certificate generated at $SEALFORGE_TLS_CERT_FILE"
        else
            echo "Using existing self-signed certificate: $SEALFORGE_TLS_CERT_FILE"
        fi
        ;;
    *)
        echo "FATAL: Unknown SEALFORGE_TLS_MODE '$SEALFORGE_TLS_MODE'. Must be 'external' or 'local-self-signed'." >&2
        exit 1
        ;;
esac

# ── Certificate validation ─────────────────────────────────────────────────

echo "Validating TLS certificate..."

# 1. File existence
if [ ! -f "$SEALFORGE_TLS_CERT_FILE" ]; then
    echo "FATAL: Certificate file $SEALFORGE_TLS_CERT_FILE does not exist" >&2
    exit 1
fi
if [ ! -f "$SEALFORGE_TLS_KEY_FILE" ]; then
    echo "FATAL: Key file $SEALFORGE_TLS_KEY_FILE does not exist" >&2
    exit 1
fi

# 2. Certificate parses
if ! openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout 2>/dev/null; then
    echo "FATAL: Certificate file $SEALFORGE_TLS_CERT_FILE cannot be parsed" >&2
    exit 1
fi
echo "  ✓ Certificate parses as valid X.509"

# 3. Key parses (RSA or EC)
if openssl rsa -in "$SEALFORGE_TLS_KEY_FILE" -noout 2>/dev/null; then
    echo "  ✓ RSA key parses successfully"
elif openssl ec -in "$SEALFORGE_TLS_KEY_FILE" -noout 2>/dev/null; then
    echo "  ✓ EC key parses successfully"
else
    echo "FATAL: Key file $SEALFORGE_TLS_KEY_FILE cannot be parsed (not RSA or EC)" >&2
    exit 1
fi

# 4. Certificate and key match — public-key SHA-256 digest comparison (RSA + EC)
CERT_PUBKEY_HASH=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -pubkey -noout | \
    openssl pkey -pubin -outform DER 2>/dev/null | openssl dgst -sha256)
KEY_PUBKEY_HASH=$(openssl pkey -in "$SEALFORGE_TLS_KEY_FILE" -pubout -outform DER 2>/dev/null | \
    openssl dgst -sha256)

if [ "$CERT_PUBKEY_HASH" != "$KEY_PUBKEY_HASH" ]; then
    echo "FATAL: Certificate and private key do not match (public key mismatch)" >&2
    exit 1
fi
echo "  ✓ Certificate and key match"

# 5. Certificate validity period
# Check notAfter (has not expired)
if ! openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -checkend 0 >/dev/null 2>&1; then
    echo "FATAL: Certificate has expired (notAfter < now)" >&2
    exit 1
fi
echo "  ✓ Certificate notAfter is in the future"

# Check notBefore (is already valid)
NOT_BEFORE_RAW=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -startdate | sed 's/notBefore=//')
NOT_BEFORE_EPOCH=$(date -d "$NOT_BEFORE_RAW" +%s 2>/dev/null || echo 0)
NOW_EPOCH=$(date +%s)
if [ "$NOW_EPOCH" -lt "$NOT_BEFORE_EPOCH" ]; then
    echo "FATAL: Certificate is not yet valid (notBefore > now)" >&2
    exit 1
fi
echo "  ✓ Certificate notBefore is in the past"

# 6. SAN matches public URL host — fail closed on mismatch
SAN_RAW=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -ext subjectAltName 2>/dev/null || echo "")

# Normalize SAN: skip header line, split by comma, trim spaces, lowercase
SAN_NORMALIZED=$(echo "$SAN_RAW" | tail -n +2 | tr ',' '\n' | sed 's/^ *//;s/ *$//' | tr '[:upper:]' '[:lower:]' | grep -v '^[[:space:]]*$')

# Determine if PUBLIC_URL_HOST is an IP address (IPv4 or IPv6)
IS_IP_ADDR="false"
case "$PUBLIC_URL_HOST" in
    *[!0-9.]*)
        # Contains non-digit/dot characters — check for IPv6 (contains colon)
        case "$PUBLIC_URL_HOST" in
            *:*) IS_IP_ADDR="true" ;;
        esac
        ;;
    *)
        # Only digits and dots — valid IPv4 if exactly 4 octets
        OCTET_COUNT=$(echo "$PUBLIC_URL_HOST" | tr '.' '\n' | grep -c .)
        [ "$OCTET_COUNT" -eq 4 ] && IS_IP_ADDR="true"
        ;;
esac

PUBLIC_URL_HOST_LOWER=$(echo "$PUBLIC_URL_HOST" | tr '[:upper:]' '[:lower:]')
SAN_MATCHES="false"

while IFS= read -r entry; do
    [ -z "$entry" ] && continue

    if [ "$IS_IP_ADDR" = "true" ]; then
        # IP matching: accept DNS:<ip>, IP Address:<ip>, ipaddress:<ip>
        case "$entry" in
            "dns:$PUBLIC_URL_HOST_LOWER"|"ip address:$PUBLIC_URL_HOST_LOWER"|"ipaddress:$PUBLIC_URL_HOST_LOWER")
                SAN_MATCHES="true"
                break
                ;;
        esac
    else
        # DNS name matching
        case "$entry" in
            "dns:$PUBLIC_URL_HOST_LOWER")
                SAN_MATCHES="true"
                break
                ;;
            "dns:*."*)
                WC_DOMAIN="${entry#dns:\*.}"
                case "$PUBLIC_URL_HOST_LOWER" in
                    *."$WC_DOMAIN")
                        PREFIX="${PUBLIC_URL_HOST_LOWER%.$WC_DOMAIN}"
                        if [ -n "$PREFIX" ] && [ "${PREFIX#*.}" = "$PREFIX" ]; then
                            SAN_MATCHES="true"
                            break
                        fi
                        ;;
                esac
                ;;
        esac
    fi
done <<EOF
$SAN_NORMALIZED
EOF

if [ "$SAN_MATCHES" = "true" ]; then
    echo "  ✓ SAN matches configured public URL host '$PUBLIC_URL_HOST'"
else
    echo "FATAL: SAN does not contain DNS:$PUBLIC_URL_HOST" >&2
    echo "       Certificate subjectAltName does not match SEALFORGE_PUBLIC_URL host" >&2
    exit 1
fi

# 7. Self-signed detection
ISSUER_DN=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -issuer | sed 's/^issuer= *//')
SUBJECT_DN=$(openssl x509 -in "$SEALFORGE_TLS_CERT_FILE" -noout -subject | sed 's/^subject= *//')
if [ "$ISSUER_DN" = "$SUBJECT_DN" ]; then
    SELF_SIGNED="true"
    echo "  ✓ Certificate is self-signed"
else
    SELF_SIGNED="false"
    echo "  ✓ Certificate is issued by a CA (not self-signed)"
fi

echo "TLS validation complete."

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

export SEALFORGE_SERVER_NAME="${PUBLIC_URL_HOST}"
export SEALFORGE_CLIENT_MAX_BODY_SIZE="${CLIENT_MAX_BODY_SIZE}"
export SEALFORGE_TLS_FINGERPRINT_SHA256="${FINGERPRINT_SHA256}"
export SEALFORGE_TLS_SUBJECT="$(sanitize_nginx "$SUBJECT_RAW")"
export SEALFORGE_TLS_ISSUER="$(sanitize_nginx "$ISSUER_RAW")"
export SEALFORGE_TLS_NOT_BEFORE="$(sanitize_nginx "$NOT_BEFORE")"
export SEALFORGE_TLS_NOT_AFTER="$(sanitize_nginx "$NOT_AFTER")"
export SEALFORGE_TLS_SAN_MATCHES="${SAN_MATCHES:-false}"
export SEALFORGE_TLS_SELF_SIGNED="${SELF_SIGNED:-false}"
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
