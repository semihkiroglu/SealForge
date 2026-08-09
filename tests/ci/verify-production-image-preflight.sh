#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
work="$(mktemp -d "${TMPDIR:-/tmp}/sealforge-image-preflight.XXXXXX")"
trap 'rm -rf -- "$work"' EXIT

fake_bin="$work/bin"
mkdir -p "$fake_bin"
register_digest="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
other_digest="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"

cat > "$fake_bin/docker" <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail

if [[ "${1:-}" == info ]]; then
    exit 0
fi

if [[ "${1:-}" != buildx || "${2:-}" != imagetools || "${3:-}" != inspect ]]; then
    printf 'unexpected fake docker call: %s\n' "$*" >&2
    exit 1
fi

reference="${4:-}"
[[ -n "$reference" && "$reference" != *@* ]] || {
    printf 'preflight must inspect a tag-only reference, got: %s\n' "$reference" >&2
    exit 1
}

case "${FAKE_DOCKER_MODE:-match}" in
    match|platform-mismatch) digest="$FAKE_REGISTER_DIGEST" ;;
    digest-mismatch) digest="$FAKE_REGISTER_OTHER_DIGEST" ;;
    *) printf 'unknown fake docker mode: %s\n' "${FAKE_DOCKER_MODE}" >&2; exit 1 ;;
esac

printf 'Name: %s\n' "$reference"
printf 'Digest: sha256:%s\n' "$digest"
printf '\nManifests:\n'
printf '  Platform: linux/arm64\n'
if [[ "${FAKE_DOCKER_MODE:-match}" == platform-mismatch ]]; then
    printf '  Platform: linux/amd64\n'
fi
DOCKER
chmod 0755 "$fake_bin/docker"

cat > "$fake_bin/uname" <<'UNAME'
#!/usr/bin/env bash
set -Eeuo pipefail
if [[ "${1:-}" == -m ]]; then
    printf 'aarch64\n'
else
    exec /usr/bin/uname "$@"
fi
UNAME
chmod 0755 "$fake_bin/uname"

run_preflight() {
    local version="$1"
    local docker_mode="$2"

    env \
        PATH="$fake_bin:$PATH" \
        SEALFORGE_IMAGE_VERSION="$version" \
        SEALFORGE_WEB_IMAGE_DIGEST="$register_digest" \
        SEALFORGE_WORKER_IMAGE_DIGEST="$register_digest" \
        SEALFORGE_NGINX_IMAGE_DIGEST="$register_digest" \
        FAKE_REGISTER_DIGEST="$register_digest" \
        FAKE_REGISTER_OTHER_DIGEST="$other_digest" \
        FAKE_DOCKER_MODE="$docker_mode" \
        bash "$ROOT/deploy/scripts/verify-production-images.sh"
}

LAST_OUTPUT=""
run_expect_rc() {
    local expected="$1"
    local label="$2"
    shift 2

    set +e
    LAST_OUTPUT="$("$@" 2>&1)"
    local actual=$?
    set -e

    if [[ "$actual" != "$expected" ]]; then
        printf 'FAIL: %s (expected rc=%s, got rc=%s)\n%s\n' \
            "$label" "$expected" "$actual" "$LAST_OUTPUT" >&2
        exit 1
    fi
    printf 'PASS: %s (rc=%s)\n' "$label" "$actual"
}

for version in \
    v1.2.3 \
    v1.2.3-alpha.1 \
    v1.2.3+build.5 \
    v1.2.3-alpha+build.5; do
    run_expect_rc 0 "valid strict SemVer $version" run_preflight "$version" match
done

for version in \
    v1.2.3.4 \
    v1.2.3..x \
    v1.2.3-.- \
    v01.2.3 \
    v1.2.3-01; do
    run_expect_rc 1 "invalid strict SemVer rejected: $version" run_preflight "$version" match
done

run_expect_rc 1 \
    "mismatched tag-to-register digest rejected" \
    run_preflight v1.2.3 digest-mismatch
[[ "$LAST_OUTPUT" == *"does not match the protected release register"* ]] || {
    printf 'FAIL: digest mismatch did not report the register comparison failure\n%s\n' "$LAST_OUTPUT" >&2
    exit 1
}

run_expect_rc 1 \
    "non-arm64 platform rejected" \
    run_preflight v1.2.3 platform-mismatch
[[ "$LAST_OUTPUT" == *"unsupported platform"* ]] || {
    printf 'FAIL: non-arm64 platform did not report the platform-set failure\n%s\n' "$LAST_OUTPUT" >&2
    exit 1
}

printf 'Production image preflight regression matrix: PASS\n'
