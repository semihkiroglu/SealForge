#!/usr/bin/env bash
set -euo pipefail

# Runtime contract test for the root-only CA init container. It intentionally
# supplies an executable-mode certificate and verifies that a separate,
# non-root worker container sees a readable, non-executable certificate target
# plus the rebuilt native CA bundle.

IMAGE="${1:-sealforge-worker-jsign:test}"
VOLUME="sealforge-ca-import-test-$$"
REJECT_VOLUME="sealforge-ca-reject-test-$$"
TRUST_DIR="$(mktemp -d)"

cleanup() {
    docker volume rm "$VOLUME" >/dev/null 2>&1 || true
    docker volume rm "$REJECT_VOLUME" >/dev/null 2>&1 || true
    rm -rf "$TRUST_DIR"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

openssl req \
    -x509 \
    -newkey rsa:2048 \
    -nodes \
    -days 1 \
    -subj "/CN=SealForge CA Import Smoke" \
    -keyout "$TRUST_DIR/smoke-ca.key" \
    -out "$TRUST_DIR/smoke-ca.crt" \
    >/dev/null 2>&1
chmod 0755 "$TRUST_DIR"
chmod 0755 "$TRUST_DIR/smoke-ca.crt"

# A certificate followed by a private key is parseable by `openssl x509` but
# must never be copied into the generated trust volume.
cat "$TRUST_DIR/smoke-ca.crt" "$TRUST_DIR/smoke-ca.key" > "$TRUST_DIR/combined.crt"
chmod 0644 "$TRUST_DIR/combined.crt"
docker volume create "$REJECT_VOLUME" >/dev/null

set +e
reject_output="$(docker run --rm \
    --user 0:0 \
    --network none \
    --cap-drop ALL \
    --security-opt no-new-privileges:true \
    --entrypoint /usr/local/bin/sealforge-import-trust.sh \
    --mount "type=volume,src=$REJECT_VOLUME,dst=/etc/ssl/certs" \
    --mount "type=bind,src=$TRUST_DIR,dst=/etc/ssl/certs/sealforge,readonly" \
    "$IMAGE" 2>&1)"
reject_status=$?
set -e
printf '%s\n' "$reject_output"

if [ "$reject_status" -eq 0 ]; then
    printf '%s\n' "ERROR: CA importer accepted a certificate file containing a private key." >&2
    exit 1
fi
case "$reject_output" in
    *"shared CA store was not changed"*) ;;
    *) printf '%s\n' "ERROR: importer failed for an unexpected reason." >&2; exit 1 ;;
esac

# Rejected input must not partially update the shared store. In particular, the
# valid smoke certificate that accompanied the rejected combined file must not
# have been copied before the importer failed.
docker run --rm \
    --user 1654:1654 \
    --read-only \
    --mount "type=volume,src=$REJECT_VOLUME,dst=/etc/ssl/certs,readonly" \
    --entrypoint /bin/sh \
    "$IMAGE" \
    -eu -c 'test ! -e /etc/ssl/certs/sealforge-local/sealforge-smoke-ca.crt'

rm -f "$TRUST_DIR/combined.crt"
docker volume create "$VOLUME" >/dev/null

docker run --rm \
    --user 0:0 \
    --network none \
    --cap-drop ALL \
    --security-opt no-new-privileges:true \
    --entrypoint /usr/local/bin/sealforge-import-trust.sh \
    --mount "type=volume,src=$VOLUME,dst=/etc/ssl/certs" \
    --mount "type=bind,src=$TRUST_DIR,dst=/etc/ssl/certs/sealforge,readonly" \
    "$IMAGE"

docker run --rm \
    --user 1654:1654 \
    --network none \
    --cap-drop ALL \
    --security-opt no-new-privileges:true \
    --read-only \
    --entrypoint /bin/sh \
    --mount "type=bind,src=$TRUST_DIR,dst=/test-input,readonly" \
    --mount "type=volume,src=$VOLUME,dst=/etc/ssl/certs,readonly" \
    "$IMAGE" \
    -eu -c '
        cert_link=/etc/ssl/certs/sealforge-smoke-ca.pem
        test -L "$cert_link"
        test -r "$cert_link"
        cert_target=$(readlink -f "$cert_link")
        test "$(stat -c %a "$cert_target")" = 644
        test ! -x "$cert_target"
        openssl verify -CAfile /etc/ssl/certs/ca-certificates.crt /test-input/smoke-ca.crt
        keytool -list -cacerts -storepass changeit \
            -alias debian:sealforge-smoke-ca.pem >/dev/null
        keytool -list -cacerts -storepass changeit \
            -alias debian:ISRG_Root_X1.pem >/dev/null
    '

EMPTY_TRUST_DIR="$TRUST_DIR/empty"
mkdir -p "$EMPTY_TRUST_DIR"
docker run --rm \
    --user 0:0 \
    --network none \
    --cap-drop ALL \
    --security-opt no-new-privileges:true \
    --entrypoint /bin/sh \
    --mount "type=volume,src=$VOLUME,dst=/etc/ssl/certs" \
    --mount "type=bind,src=$TRUST_DIR,dst=/test-input,readonly" \
    "$IMAGE" \
    -eu -c '
        keytool -importcert -trustcacerts -noprompt -cacerts -storepass changeit \
            -alias debian:sealforge-orphan.pem -file /test-input/smoke-ca.crt >/dev/null
    '

docker run --rm \
    --user 0:0 \
    --network none \
    --cap-drop ALL \
    --security-opt no-new-privileges:true \
    --entrypoint /usr/local/bin/sealforge-import-trust.sh \
    --mount "type=volume,src=$VOLUME,dst=/etc/ssl/certs" \
    --mount "type=bind,src=$EMPTY_TRUST_DIR,dst=/etc/ssl/certs/sealforge,readonly" \
    "$IMAGE"

if docker run --rm \
    --user 1654:1654 \
    --read-only \
    --mount "type=volume,src=$VOLUME,dst=/etc/ssl/certs,readonly" \
    --entrypoint /bin/sh \
    "$IMAGE" \
    -eu -c 'keytool -list -cacerts -storepass changeit -alias debian:sealforge-smoke-ca.pem >/dev/null 2>&1'; then
    printf '%s\n' "ERROR: stale SealForge CA remains in the Java keystore." >&2
    exit 1
fi

if docker run --rm \
    --user 1654:1654 \
    --read-only \
    --mount "type=volume,src=$VOLUME,dst=/etc/ssl/certs,readonly" \
    --entrypoint /bin/sh \
    "$IMAGE" \
    -eu -c 'keytool -list -cacerts -storepass changeit -alias debian:sealforge-orphan.pem >/dev/null 2>&1'; then
    printf '%s\n' "ERROR: orphaned SealForge Java alias remains in the keystore." >&2
    exit 1
fi

printf '%s\n' "Stale and orphaned SealForge Java trust aliases removed; Debian alias preserved."
printf '%s\n' "CA import runtime contract passed for $IMAGE."
