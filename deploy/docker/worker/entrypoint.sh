#!/bin/sh
# SealForge Worker Entrypoint
# Imports mounted trust certificates into the system CA store,
# then drops privileges to the APP_UID user and launches the worker.
#
# Mounted trust certificates are expected at:
#   /etc/ssl/certs/sealforge/*.crt
#
# The directory is mounted read-only by Docker Compose.

set -e

TRUST_MOUNT_DIR="/etc/ssl/certs/sealforge"

if [ -d "$TRUST_MOUNT_DIR" ]; then
    echo "Importing trust certificates from $TRUST_MOUNT_DIR..."

    # Ensure target directory exists
    mkdir -p /usr/local/share/ca-certificates

    cert_count=0
    for cert_file in "$TRUST_MOUNT_DIR"/*.crt "$TRUST_MOUNT_DIR"/*.pem; do
        if [ -f "$cert_file" ]; then
            cp "$cert_file" "/usr/local/share/ca-certificates/sealforge-$(basename "$cert_file")"
            cert_count=$((cert_count + 1))
        fi
    done

    if [ "$cert_count" -gt 0 ]; then
        echo "Found $cert_count certificate file(s). Updating CA store..."
        update-ca-certificates --fresh > /dev/null 2>&1
        echo "CA store updated successfully."
    else
        echo "No certificate files found in $TRUST_MOUNT_DIR — skipping CA import."
    fi
else
    echo "Trust mount directory $TRUST_MOUNT_DIR not found — skipping CA import."
fi

# Drop privileges to APP_UID if running as root
if [ "$(id -u)" = "0" ] && [ -n "$APP_UID" ]; then
    echo "Dropping privileges to UID $APP_UID..."
    APP_USER=$(getent passwd "$APP_UID" | cut -d: -f1)
    if [ -n "$APP_USER" ]; then
        echo "Resolved UID $APP_UID to user \"$APP_USER\""
        exec su -s /bin/sh -c "exec dotnet /app/SealForge.Worker.Jsign.dll" "$APP_USER" -- "$@"
    else
        echo "WARNING: Cannot resolve UID $APP_UID to a user — running as root"
    fi
fi

# Launch the .NET worker application
exec dotnet /app/SealForge.Worker.Jsign.dll "$@"
