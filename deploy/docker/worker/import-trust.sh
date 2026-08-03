#!/bin/sh
# SealForge Worker — Trust Certificate Import (init container)
#
# Imports mounted trust certificates into the system CA store and exits.
# Runs as root in the dedicated `sealforge-worker-ca-init` one-shot container;
# the worker container itself runs non-root and never performs this step.
#
# Mounted trust certificates are expected at:
#   /etc/ssl/certs/sealforge/*.crt
#
# The directory is mounted read-only by Docker Compose.
#
# Rules:
#   - Only .crt files are accepted (Debian update-ca-certificates activates .crt).
#   - .pem files are rejected with a warning.
#   - Each .crt must contain exactly one PEM certificate — DER, PKCS#7, and
#     private keys are rejected without printing secrets.
#   - Stale sealforge-* anchors from prior runs are cleaned before importing.

set -e

TRUST_MOUNT_DIR="/etc/ssl/certs/sealforge"
CA_CERTS_DIR="/usr/local/share/ca-certificates"
ETC_CA_DIR="/etc/ssl/certs"

echo "=== SealForge Worker Trust Certificate Import (init) ==="

if [ ! -d "$TRUST_MOUNT_DIR" ]; then
    echo "Trust mount directory $TRUST_MOUNT_DIR not found — skipping CA import."
    exit 0
fi

# ── Clean up stale sealforge-* anchors from prior runs ──────────
echo "Cleaning up stale sealforge-* anchors..."
stale_count=0
for stale in "$CA_CERTS_DIR"/sealforge-*; do
    if [ -f "$stale" ]; then
        rm -f "$stale"
        stale_count=$((stale_count + 1))
    fi
done
# Also clean symlinks in /etc/ssl/certs left by update-ca-certificates
for stale_link in "$ETC_CA_DIR"/sealforge-*.pem; do
    if [ -f "$stale_link" ] || [ -L "$stale_link" ]; then
        rm -f "$stale_link"
    fi
done
if [ "$stale_count" -gt 0 ]; then
    echo "Removed $stale_count stale sealforge-* anchor(s)."
else
    echo "No stale anchors found."
fi

# ── Validate and import .crt files ──────────────────────────────
echo "Scanning $TRUST_MOUNT_DIR for certificates..."

cert_count=0
rejected_count=0
rejected_names=""

for cert_file in "$TRUST_MOUNT_DIR"/*.crt; do
    [ -f "$cert_file" ] || continue

    # Validate: must be a single PEM certificate
    if ! openssl x509 -in "$cert_file" -noout 2>/dev/null; then
        echo "WARNING: Rejecting $cert_file — not a valid single X.509 certificate (may be DER, PKCS#7, or private key)."
        rejected_count=$((rejected_count + 1))
        rejected_names="$rejected_names $(basename "$cert_file")"
        continue
    fi

    cp "$cert_file" "$CA_CERTS_DIR/sealforge-$(basename "$cert_file")"
    cert_count=$((cert_count + 1))
    echo "  OK: $(basename "$cert_file")"
done

# ── Warn about .pem files (not imported) ────────────────────────
for pem_file in "$TRUST_MOUNT_DIR"/*.pem; do
    if [ -f "$pem_file" ]; then
        echo "WARNING: Ignoring $pem_file — Debian update-ca-certificates activates .crt files only. Rename to .crt to import."
        rejected_count=$((rejected_count + 1))
        rejected_names="$rejected_names $(basename "$pem_file")"
    fi
done

# ── Summary ─────────────────────────────────────────────────────
if [ "$cert_count" -gt 0 ]; then
    echo ""
    echo "Imported $cert_count certificate(s). Updating CA store..."
    update-ca-certificates --fresh > /dev/null 2>&1
    echo "CA store updated successfully."
else
    echo "No valid .crt files found in $TRUST_MOUNT_DIR — skipping CA import."
fi

if [ "$rejected_count" -gt 0 ]; then
    echo "WARNING: $rejected_count file(s) were rejected:$rejected_names"
    echo "Only single-certificate PEM files with .crt extension are accepted."
    exit 1
fi
