#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# Verify the operator-provided production image contract before Compose reads
# docker-compose.prod.yml. Docker Hub authentication is intentionally external
# to this script and must already be established with `docker login docker.io`.
# The preflight inspects tag-only references so the registry tag is bound to the
# digest recorded in the protected release register before Compose uses it.

VERSION="${SEALFORGE_IMAGE_VERSION:-v1.0.0-beta.5}"
REGISTRY="docker.io/semihkiroglu/sealforge"

fail() {
    printf 'ERROR: %s\n' "$*" >&2
    exit 1
}

pass() {
    printf 'PASS: %s\n' "$*"
}

is_strict_semver() {
    local value="$1"
    local prerelease=""
    local number
    local identifier
    local docker_tag

    [[ "$value" == v* ]] || return 1

    # Release tags are used verbatim in Docker references below. Accept only
    # the intersection of official SemVer and Docker tag grammar: SemVer
    # build metadata (+...) is valid SemVer but invalid in a Docker tag.
    [[ "$value" != *+* ]] || return 1
    docker_tag="worker-jsign-${value}"
    [[ "$docker_tag" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$ ]] || return 1
    value="${value#v}"

    if [[ "$value" == *-* ]]; then
        prerelease="${value#*-}"
        value="${value%%-*}"
        [[ -n "$prerelease" && "$prerelease" != .* && "$prerelease" != *. && "$prerelease" != *..* ]] || return 1
        while IFS= read -r identifier; do
            [[ "$identifier" =~ ^[0-9A-Za-z-]+$ ]] || return 1
            # SemVer permits a lone hyphen as a non-numeric prerelease identifier.
            if [[ "$identifier" =~ ^[0-9]+$ && "$identifier" != 0 && "$identifier" == 0* ]]; then
                return 1
            fi
        done < <(printf '%s\n' "$prerelease" | tr '.' '\n')
    fi

    [[ "$value" =~ ^([0-9]+)\.([0-9]+)\.([0-9]+)$ ]] || return 1
    for number in "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}" "${BASH_REMATCH[3]}"; do
        [[ "$number" == 0 || "$number" != 0* ]] || return 1
    done
}

is_strict_semver "$VERSION" \
    || fail "SEALFORGE_IMAGE_VERSION is not a strict SemVer release tag: $VERSION"

case "$(uname -m)" in
    aarch64|arm64) ;;
    *) fail "the registered production images support linux/arm64 only; host architecture is $(uname -m)" ;;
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
    local platform_count=0
    local platform

    [[ "$digest" =~ ^[0-9a-f]{64}$ ]] \
        || fail "$digest_var must be the 64-character lowercase SHA-256 index digest from the protected release register"

    case "$component" in
        WEB) tag_reference="${REGISTRY}:web-${VERSION}" ;;
        WORKER) tag_reference="${REGISTRY}:worker-jsign-${VERSION}" ;;
        NGINX) tag_reference="${REGISTRY}:nginx-${VERSION}" ;;
        *) fail "unknown production image component: $component" ;;
    esac

    if formatted_digest="$(docker buildx imagetools inspect --format '{{.Manifest.Digest}}' "$tag_reference" 2>/dev/null)"; then
        [[ "$formatted_digest" =~ ^sha256:[0-9a-f]{64}$ ]] \
            || fail "registry inspection returned a non-canonical image index digest for $tag_reference"
        actual_digest="${formatted_digest#sha256:}"
    else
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

    if [[ -z "$output" ]]; then
        if ! output="$(docker buildx imagetools inspect "$tag_reference" 2>&1)"; then
            printf '%s\n' "$output" >&2
            fail "could not inspect $tag_reference; run docker login docker.io and verify the protected release register"
        fi
    fi
    printf '%s\n' "$output"

    [[ "$actual_digest" == "$digest" ]] \
        || fail "registry digest does not match the protected release register for $tag_reference"

    while IFS= read -r platform; do
        [[ -n "$platform" ]] || continue
        platform_count=$((platform_count + 1))
        [[ "$platform" == "linux/arm64" ]] \
            || fail "$tag_reference publishes unsupported platform: $platform (linux/arm64 only)"
    done < <(printf '%s\n' "$output" | awk '$1 == "Platform:" {print $2}')
    [[ "$platform_count" -gt 0 ]] \
        || fail "$tag_reference does not publish a detectable linux/arm64 platform"

    pass "$component image tag digest and linux/arm64-only manifest verified"
}

inspect_image WEB
inspect_image WORKER
inspect_image NGINX

pass "production image preflight passed for $VERSION (linux/arm64 only)"
