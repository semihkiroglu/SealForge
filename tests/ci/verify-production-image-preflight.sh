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

format_requested=false
if [[ "${4:-}" == --format ]]; then
    [[ "${5:-}" == "{{.Manifest.Digest}}" ]] || {
        printf 'unexpected fake docker format: %s\n' "${5:-}" >&2
        exit 1
    }
    reference="${6:-}"
    format_requested=true
else
    reference="${4:-}"
fi
[[ -n "$reference" && "$reference" != *@* ]] || {
    printf 'preflight must inspect a tag-only reference, got: %s\n' "$reference" >&2
    exit 1
}

case "${FAKE_DOCKER_MODE:-match}" in
    match|platform-mismatch|format-fallback-match|no-prefix|nested-only|duplicate-mismatch)
        digest="$FAKE_REGISTER_DIGEST" ;;
    digest-mismatch|format-digest-mismatch)
        digest="$FAKE_REGISTER_OTHER_DIGEST" ;;
    *) printf 'unknown fake docker mode: %s\n' "${FAKE_DOCKER_MODE}" >&2; exit 1 ;;
esac

# --format-digest-mismatch: --format returns register digest, plain returns other.
# This exercises the cross-check that both --format and plain inspect must agree.
format_digest_val="$FAKE_REGISTER_DIGEST"
if [[ "${FAKE_DOCKER_MODE:-match}" == format-digest-mismatch ]]; then
    format_digest_val="$FAKE_REGISTER_DIGEST"
    digest="$FAKE_REGISTER_OTHER_DIGEST"
fi

if [[ "$format_requested" == true ]]; then
    case "${FAKE_DOCKER_MODE:-match}" in
        no-prefix|nested-only|duplicate-mismatch|format-fallback-match)
            printf 'fake docker does not support structured digest output\n' >&2
            exit 2 ;;
        format-digest-mismatch)
            printf 'sha256:%s\n' "$format_digest_val"; exit 0 ;;
        *) printf 'sha256:%s\n' "$digest"; exit 0 ;;
    esac
fi

printf 'Name: %s\n' "$reference"
case "${FAKE_DOCKER_MODE:-match}" in
    no-prefix)
        printf 'Digest: %s\n' "$digest" ;;
    nested-only)
        printf '  Digest: sha256:%s\n' "$digest" ;;
    duplicate-mismatch)
        printf 'Digest: sha256:%s\n' "$digest"
        printf 'Digest: sha256:%s\n' "$FAKE_REGISTER_OTHER_DIGEST" ;;
    *)
        printf 'Digest: sha256:%s\n' "$digest" ;;
esac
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

# ---------------------------------------------------------------------------
# Cross-contract version grammar: builder and preflight accept/reject the
# IDENTICAL set.  Asserted here because the preflight sources
# tests/ci/version-grammar.sh (shared with build-release.sh).
# ---------------------------------------------------------------------------
source "$ROOT/tests/ci/version-grammar.sh"

cross_contract_report=""
for version in \
    v1.2.3 \
    v1.2.3-alpha.1 \
    v1.2.3-- \
    v1.2.3-alpha.-; do
    if is_strict_semver "$version"; then
        cross_contract_report+="ACCEPT: $version"$'\n'
    else
        printf 'FAIL: cross-contract — shared validator rejected %s (expected ACCEPT)\n' "$version" >&2
        exit 1
    fi
done
for version in \
    v1.2.3+build.5 \
    v1.2.3.4 \
    v1.2.3..x \
    v01.2.3 \
    v1.2.3-01; do
    if ! is_strict_semver "$version"; then
        cross_contract_report+="REJECT: $version"$'\n'
    else
        printf 'FAIL: cross-contract — shared validator accepted %s (expected REJECT)\n' "$version" >&2
        exit 1
    fi
done
printf 'Cross-contract version grammar matrix (shared tests/ci/version-grammar.sh):\n%s' "$cross_contract_report"

# ---------------------------------------------------------------------------
# Preflight regression matrix
# ---------------------------------------------------------------------------

for version in \
    v1.2.3 \
    v1.2.3-alpha.1 \
    v1.2.3-- \
    v1.2.3-alpha.-; do
    run_expect_rc 0 "valid strict SemVer and Docker tag $version" run_preflight "$version" match
done

for version in \
    v1.2.3+build.5 \
    v1.2.3-alpha+build.5 \
    v1.2.3.4 \
    v1.2.3..x \
    v01.2.3 \
    v1.2.3-01; do
    # '+' is valid SemVer metadata but invalid in the Docker tag used by buildx.
    run_expect_rc 1 "invalid SemVer/Docker tag rejected: $version" run_preflight "$version" match
done

run_expect_rc 0 \
    "strict fallback accepts one canonical top-level digest" \
    run_preflight v1.2.3 format-fallback-match

for digest_mode in no-prefix nested-only duplicate-mismatch; do
    run_expect_rc 1 \
        "ambiguous or non-canonical digest rejected: $digest_mode" \
        run_preflight v1.2.3 "$digest_mode"
done

run_expect_rc 1 \
    "mismatched tag-to-register digest rejected" \
    run_preflight v1.2.3 digest-mismatch
[[ "$LAST_OUTPUT" == *"does not match the protected release register"* ]] || {
    printf 'FAIL: digest mismatch did not report the register comparison failure\n%s\n' "$LAST_OUTPUT" >&2
    exit 1
}

# R9-F2: format-digest-A / plain-digest-B cross-check.
# --format returns register digest; plain inspect returns a different digest.
# The cross-check in verify-production-images.sh must hard-fail.
run_expect_rc 1 \
    "format digest A / plain digest B cross-check rejected" \
    run_preflight v1.2.3 format-digest-mismatch
[[ "$LAST_OUTPUT" == *"immutable tag resolution violated"* ]] || {
    printf 'FAIL: format-digest-mismatch did not report the cross-check violation\n%s\n' "$LAST_OUTPUT" >&2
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
