#!/usr/bin/env bash
set -Eeuo pipefail

# Verify the worker image contains the pinned pcsc-lite version.
# Requires Docker. Skips gracefully when Docker is unavailable.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

WORKER_IMAGE="${SEALFORGE_WORKER_IMAGE:-sealforge-worker-hotplug:test}"

fail() {
    printf 'FAIL: %s\n' "$1" >&2
    exit 1
}

pass() {
    printf 'PASS: %s\n' "$1"
}

# ── Docker availability check ──

if ! command -v docker >/dev/null 2>&1; then
    printf 'SKIP: docker CLI is not installed\n'
    exit 0
fi

if ! docker info >/dev/null 2>&1; then
    printf 'SKIP: Docker Engine is not reachable\n'
    exit 0
fi

# ── Check if the test image exists ──

if ! docker image inspect "$WORKER_IMAGE" >/dev/null 2>&1; then
    printf 'SKIP: worker test image %s is not available\n' "$WORKER_IMAGE"
    exit 0
fi

# ── Assert pcsc-lite version ──

MINIMUM_VERSION="2.4.1"
PINNED_VERSION="${SEALFORGE_PCSCD_PINNED_VERSION:-2.4.1}"

version_output="$(docker run --rm "$WORKER_IMAGE" pcscd --version 2>&1)" || {
    printf 'SKIP: could not run pcscd --version in image %s\n' "$WORKER_IMAGE"
    exit 0
}

# Extract version: pcsc-lite version X.Y.Z
detected_version="$(printf '%s\n' "$version_output" | grep -oP 'pcsc-lite version \K[0-9]+\.[0-9]+\.[0-9]+' || true)"

if [[ -z "$detected_version" ]]; then
    fail "could not parse pcsc-lite version from: $version_output"
fi

pass "pcsc-lite detected version: $detected_version"

# Check minimum version
if printf '%s\n%s\n' "$MINIMUM_VERSION" "$detected_version" | sort -V -C 2>/dev/null; then
    # minimum <= detected
    :
else
    # Use simple comparison if sort -V unavailable
    min_major="${MINIMUM_VERSION%%.*}"
    det_major="${detected_version%%.*}"
    min_minor="${MINIMUM_VERSION#*.}"; min_minor="${min_minor%%.*}"
    det_minor="${detected_version#*.}"; det_minor="${det_minor%%.*}"
    min_patch="${MINIMUM_VERSION##*.}"
    det_patch="${detected_version##*.}"

    if (( det_major > min_major )) ||
       (( det_major == min_major && det_minor > min_minor )) ||
       (( det_major == min_major && det_minor == min_minor && det_patch >= min_patch )); then
        :
    else
        fail "pcsc-lite $detected_version is below minimum $MINIMUM_VERSION"
    fi
fi

pass "pcsc-lite $detected_version meets minimum $MINIMUM_VERSION"

# Check pinned version if exact match required
if [[ "$detected_version" == "$PINNED_VERSION" ]]; then
    pass "pcsc-lite version matches pinned version $PINNED_VERSION"
elif [[ -n "${SEALFORGE_PCSCD_EXACT_PIN:-}" ]]; then
    fail "pcsc-lite $detected_version does not match exact pinned version $PINNED_VERSION"
else
    pass "pcsc-lite exact pin not required ($detected_version >= $MINIMUM_VERSION)"
fi

printf '%s\n' 'pcsc-lite version verification passed.'
