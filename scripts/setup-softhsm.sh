#!/bin/bash
set -euo pipefail
TOKEN_LABEL="${SEALFORGE_SOFTHSM_TOKEN_LABEL:-SealForgeTest}"
TOKEN_PIN="${SEALFORGE_SOFTHSM_TOKEN_PIN:-1234}"
KEY_ID="${SEALFORGE_SOFTHSM_KEY_ID:-A1B2}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SOFTHSM_DIR="${SCRIPT_DIR}/.softhsm"
TOKEN_DIR="${SEALFORGE_SOFTHSM_TOKEN_DIR:-/tmp/sealforge-softhsm-tokens}"
PKCS11_MODULE="/usr/lib/softhsm/libsofthsm2.so"

mkdir -p "${SOFTHSM_DIR}" "${TOKEN_DIR}"
cat > "${SOFTHSM_DIR}/softhsm2.conf" << CONFEOF
directories.tokendir = ${TOKEN_DIR}
objectstore.backend = file
log.level = ERROR
CONFEOF
export SOFTHSM2_CONF="${SOFTHSM_DIR}/softhsm2.conf"

EXISTING_SLOT=$(softhsm2-util --show-slots 2>/dev/null | grep -oP 'Slot \K[0-9]+' | head -1 || true)
[ -n "${EXISTING_SLOT}" ] && { softhsm2-util --delete-token --token "${TOKEN_LABEL}" 2>/dev/null || true; rm -rf "${TOKEN_DIR}"/*; }

mkdir -p "${TOKEN_DIR}"
softhsm2-util --init-token --slot 0 --label "${TOKEN_LABEL}" --pin "${TOKEN_PIN}" --so-pin "${TOKEN_PIN}" > /dev/null 2>&1
SLOT_ID=$(softhsm2-util --show-slots 2>/dev/null | grep -oP 'Slot \K[0-9]+' | head -1)

pkcs11-tool --module "${PKCS11_MODULE}" --slot "${SLOT_ID}" --login --pin "${TOKEN_PIN}" \
    --keypairgen --key-type RSA:2048 --id "${KEY_ID}" --label "sealforge-test-key" > /dev/null 2>&1

CERT_PEM="${SOFTHSM_DIR}/test-cert.pem"
openssl req -new -newkey rsa:2048 -nodes -keyout "${SOFTHSM_DIR}/test-key.pem" \
    -x509 -days 3650 -subj "/CN=SealForge Test Signing/O=SealForge Dev/OU=Testing" \
    -addext "keyUsage=digitalSignature" -addext "extendedKeyUsage=codeSigning" \
    -out "${CERT_PEM}" 2>/dev/null

CERT_DER=$(mktemp)
openssl x509 -in "${CERT_PEM}" -outform DER -out "${CERT_DER}" 2>/dev/null
pkcs11-tool --module "${PKCS11_MODULE}" --slot "${SLOT_ID}" --login --pin "${TOKEN_PIN}" \
    --write-object "${CERT_DER}" --type cert --id "${KEY_ID}" --label "sealforge-test-cert" > /dev/null 2>&1
rm -f "${CERT_DER}"

CERT_THUMBPRINT=$(openssl x509 -in "${CERT_PEM}" -noout -fingerprint -sha1 | sed 's/.*=//' | tr -d ':')
cat > "${SOFTHSM_DIR}/.env.softhsm" << ENVEOF
SOFTHSM2_CONF=${SOFTHSM_DIR}/softhsm2.conf
WORKER_PKCS11_MODULE_PATH=${PKCS11_MODULE}
WORKER_CERT_THUMBPRINT=${CERT_THUMBPRINT}
WORKER_TOKEN_PIN=${TOKEN_PIN}
WORKER_TOKEN_LABEL=${TOKEN_LABEL}
WORKER_KEY_ID=${KEY_ID}
SEALFORGE_SOFTHSM_TOKEN_DIR=${TOKEN_DIR}
ENVEOF

echo "Done. Thumbprint: ${CERT_THUMBPRINT}"
