#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# Verify the operator-provided production image contract before Compose reads
# docker-compose.prod.yml. Docker Hub authentication is intentionally external
# to this script and must already be established with `docker login docker.io`.
# The preflight inspects tag-only references so the registry tag is bound to the
# digest recorded in the protected release register before Compose uses it.

VERSION="${SEALFORGE_IMAGE_VERSION:?SEALFORGE_IMAGE_VERSION is required from the protected release register}"
REGISTRY="docker.io/sealforge"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
source "$ROOT/deploy/scripts/version-grammar.sh"

fail() {
    printf 'ERROR: %s\n' "$*" >&2
    exit 1
}

pass() {
    printf 'PASS: %s\n' "$*"
}

is_strict_semver "$VERSION" \
    || fail "SEALFORGE_IMAGE_VERSION is not a strict SemVer release tag: $VERSION"

case "$(uname -m)" in
    x86_64|amd64) HOST_PLATFORM="linux/amd64" ;;
    aarch64|arm64) HOST_PLATFORM="linux/arm64" ;;
    *) fail "unsupported host architecture: $(uname -m); supported: linux/amd64, linux/arm64" ;;
esac

command -v docker >/dev/null 2>&1 || fail "docker CLI is required"
docker info >/dev/null 2>&1 || fail "Docker Engine is unavailable; authenticate and start Docker before the preflight"

inspect_image() {
    local component="$1"
    local digest_var="SEALFORGE_${component^^}_IMAGE_DIGEST"
    local digest="${!digest_var:-}"
    local tag_reference=""
    local output=""
    local formatted_digest=""
    local actual_digest=""
    local plain_digest=""
    local platform_count=0
    local host_platform_seen=false
    local platform

    [[ "$digest" =~ ^[0-9a-f]{64}$ ]] \
        || fail "$digest_var must be the 64-character lowercase SHA-256 index digest from the protected release register"

    case "$component" in
        WEB) tag_reference="${REGISTRY}/web:${VERSION}" ;;
        WORKER) tag_reference="${REGISTRY}/worker-jsign:${VERSION}" ;;
        NGINX)
            # Nginx uses the stock official image; read the pinned digest
            # from the base Compose file instead of an operator env var.
            local compose_file="$ROOT/docker-compose.yml"
            [[ -f "$compose_file" ]] \
                || fail "base docker-compose.yml not found at $compose_file"
            local nginx_image
            nginx_image="$(awk '/^  nginx:/{found=1} found && /image:/{gsub(/^ *image: *"/, ""); gsub(/"$/, ""); print; exit}' "$compose_file")"
            [[ -n "$nginx_image" ]] \
                || fail "could not parse nginx image from $compose_file"
            # Validate the image string: official index, tag, and digest.
            if [[ "$nginx_image" =~ ^docker\.io/library/nginx:([0-9A-Za-z._-]+)@sha256:([0-9a-f]{64})$ ]]; then
                tag_reference="docker.io/library/nginx:${BASH_REMATCH[1]}"
                digest="${BASH_REMATCH[2]}"
            else
                fail "nginx image in $compose_file is not a pinned official index: $nginx_image"
            fi
            ;;
        *) fail "unknown production image component: $component" ;;
    esac

    # Step 1 — structured digest via --format (canonical path).
    if formatted_digest="$(docker buildx imagetools inspect --format '{{.Manifest.Digest}}' "$tag_reference" 2>/dev/null)"; then
        [[ "$formatted_digest" =~ ^sha256:[0-9a-f]{64}$ ]] \
            || fail "registry inspection returned a non-canonical image index digest for $tag_reference"
        actual_digest="${formatted_digest#sha256:}"
    else
        # Fallback — plain inspect with canonical awk parser.
        if ! output="$(docker buildx imagetools inspect "$tag_reference" 2>&1)"; then
            printf '%s\n' "$output" >&2
            fail "could not inspect $tag_reference; run docker login docker.io and verify the protected release register"
        fi
        if ! actual_digest="$(printf '%s\n' "$output" | awk '
            BEGIN { count = 0; invalid = 0 }
            /Digest:/ {
                if ($0 ~ /^Digest:[[:space:]]+sha256:[0-9a-f]{64}[[:space:]]*$/) {
                    count++
                    value = $0
                    sub(/^Digest:[[:space:]]+sha256:/, "", value)
                    sub(/[[:space:]]*$/, "", value)
                } else {
                    invalid = 1
                }
            }
            END {
                if (count != 1 || invalid) exit 1
                print value
            }
        ')"; then
            fail "registry inspection did not return exactly one top-level sha256 image index digest for $tag_reference"
        fi
        [[ "$actual_digest" =~ ^[0-9a-f]{64}$ ]] \
            || fail "registry inspection did not return a valid top-level image index digest for $tag_reference"
    fi

    # Step 2 — plain inspect for platform info AND cross-check digest.
    # Always fetch plain output so platform attestation and the cross-check
    # digest come from the SAME single inspect call.
    if ! output="$(docker buildx imagetools inspect "$tag_reference" 2>&1)"; then
        printf '%s\n' "$output" >&2
        fail "could not inspect $tag_reference; run docker login docker.io and verify the protected release register"
    fi

    # Extract digest from the plain output and cross-check it against the
    # --format digest.  If they differ the mutable tag resolved to two
    # different descriptors across two independent lookups — hard-fail.
    if plain_digest="$(printf '%s\n' "$output" | awk '
        BEGIN { count = 0; invalid = 0 }
        /Digest:/ {
            if ($0 ~ /^Digest:[[:space:]]+sha256:[0-9a-f]{64}[[:space:]]*$/) {
                count++
                value = $0
                sub(/^Digest:[[:space:]]+sha256:/, "", value)
                sub(/[[:space:]]*$/, "", value)
            } else {
                invalid = 1
            }
        }
        END {
            if (count != 1 || invalid) exit 1
            print value
        }
    ')"; then
        [[ "$plain_digest" =~ ^[0-9a-f]{64}$ ]] \
            || fail "plain inspect did not return a valid top-level image index digest for $tag_reference"
        [[ "$plain_digest" == "$actual_digest" ]] \
            || fail "registry digest mismatch between plain inspect ($plain_digest) and --format ($actual_digest) for $tag_reference; immutable tag resolution violated"
    else
        # If plain inspect could not produce a canonical digest, at minimum
        # the --format digest must still match the register (already checked
        # above when --format succeeded, or the fallback already validated
        # plain_digest against the register).  A poisoned --format that
        # returns A while plain returns non-canonical output is a fail.
        fail "plain inspect did not return exactly one top-level sha256 image index digest for $tag_reference"
    fi

    printf '%s\n' "$output"

    [[ "$actual_digest" == "$digest" ]] \
        || fail "registry digest does not match the protected release register for $tag_reference"

    while IFS= read -r platform; do
        [[ -n "$platform" ]] || continue
        # Attestation manifests (buildx provenance/SBOM) surface as
        # unknown/unknown in the index — they are not runnable platforms and
        # must not fail the platform gate.
        [[ "$platform" == "unknown/unknown" ]] && continue
        platform_count=$((platform_count + 1))
        [[ "$platform" == "linux/amd64" || "$platform" == "linux/arm64" ]] \
            || fail "$tag_reference publishes unsupported platform: $platform (supported: linux/amd64, linux/arm64)"
        [[ "$platform" == "$HOST_PLATFORM" ]] && host_platform_seen=true
    done < <(printf '%s\n' "$output" | awk '$1 == "Platform:" {print $2}')
    [[ "$platform_count" -gt 0 ]] \
        || fail "$tag_reference does not publish a detectable runnable platform"
    [[ "$host_platform_seen" == true ]] \
        || fail "$tag_reference does not publish the host platform $HOST_PLATFORM"

    pass "$component image tag digest and $HOST_PLATFORM manifest verified"
}

inspect_image WEB
inspect_image WORKER
inspect_image NGINX

pass "production image preflight passed for $VERSION ($HOST_PLATFORM)"
