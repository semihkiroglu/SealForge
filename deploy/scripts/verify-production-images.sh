#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# Verify the operator-provided production image contract before Compose reads
# docker-compose.prod.yml. Docker Hub authentication is intentionally external
# to this script and must already be established with `docker login docker.io`.

VERSION="${SEALFORGE_IMAGE_VERSION:-v1.0.0-beta.5}"
REGISTRY="docker.io/semihkiroglu/sealforge"

fail() {
    printf 'ERROR: %s\n' "$*" >&2
    exit 1
}

pass() {
    printf 'PASS: %s\n' "$*"
}

[[ "$VERSION" =~ ^v[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]] \
    || fail "SEALFORGE_IMAGE_VERSION is not a strict SemVer release tag: $VERSION"

case "$(uname -m)" in
    aarch64|arm64) ;;
    *) fail "the registered beta.5 production images support linux/arm64 only; host architecture is $(uname -m)" ;;
esac

command -v docker >/dev/null 2>&1 || fail "docker CLI is required"
docker info >/dev/null 2>&1 || fail "Docker Engine is unavailable; authenticate and start Docker before the preflight"

inspect_image() {
    local component="$1"
    local digest_var="SEALFORGE_${component^^}_IMAGE_DIGEST"
    local digest="${!digest_var:-}"
    local reference=""
    local output

    [[ "$digest" =~ ^[0-9a-f]{64}$ ]] \
        || fail "$digest_var must be the 64-character lowercase SHA-256 index digest from the protected release register"

    case "$component" in
        WEB) reference="${REGISTRY}:web-${VERSION}@sha256:${digest}" ;;
        WORKER) reference="${REGISTRY}:worker-jsign-${VERSION}@sha256:${digest}" ;;
        NGINX) reference="${REGISTRY}:nginx-${VERSION}@sha256:${digest}" ;;
        *) fail "unknown production image component: $component" ;;
    esac

    if ! output="$(docker buildx imagetools inspect "$reference" 2>&1)"; then
        printf '%s\n' "$output" >&2
        fail "could not inspect $reference; run docker login docker.io and verify the protected release register"
    fi
    printf '%s\n' "$output"
    printf '%s\n' "$output" | tr -s ' ' | grep -F "Digest: sha256:${digest}" >/dev/null \
        || fail "registry digest does not match the protected release register for $reference"
    printf '%s\n' "$output" | tr -s ' ' | grep -F 'Platform: linux/arm64' >/dev/null \
        || fail "$reference does not publish the registered linux/arm64 platform"
    pass "$component image index and linux/arm64 manifest verified"
}

inspect_image WEB
inspect_image WORKER
inspect_image NGINX

pass "production image preflight passed for $VERSION (linux/arm64 only)"
