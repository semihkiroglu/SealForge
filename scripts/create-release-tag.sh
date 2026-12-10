#!/usr/bin/env bash
# Create and verify a signed release tag. Pushing is explicit so a typo cannot
# accidentally trigger a release build.
set -Eeuo pipefail
IFS=$'\n\t'

usage() {
    cat <<'EOF'
Usage: scripts/create-release-tag.sh VERSION [--push]

VERSION must be a strict v-prefixed semver tag (for example v1.0.0).
The worktree must be clean and HEAD must match origin/main. The tag is created
with the configured GPG signing key and verified before it is used.

  --push    Push the tag to origin after verification (triggers CI/release).
EOF
}

case "${1:-}" in
    -h|--help) usage; exit 0 ;;
esac

VERSION="${1:-}"
PUSH=false
case "${2:-}" in
    "") ;;
    --push) PUSH=true ;;
    -h|--help) usage; exit 0 ;;
    *) printf 'ERROR: unknown option: %s\n' "$2" >&2; exit 2 ;;
esac
if [[ -z "$VERSION" ]]; then
    usage >&2
    exit 2
fi

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd "$ROOT"

fail() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
is_strict_semver() {
    [[ "$1" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]
}

is_strict_semver "$VERSION" || fail "VERSION must look like v1.2.3 or v1.2.3-rc.1."

[[ -z "$(git status --porcelain --untracked-files=all)" ]] \
    || fail "The worktree must be clean before creating a release tag."

git fetch --quiet origin main
[[ "$(git rev-parse --abbrev-ref HEAD)" == "main" ]] \
    || fail "Create release tags from main."
[[ "$(git rev-parse HEAD)" == "$(git rev-parse origin/main)" ]] \
    || fail "HEAD must match origin/main; pull or push first."

project_version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)"
[[ -n "$project_version" ]] || fail "Could not read <Version> from Directory.Build.props."
[[ "$VERSION" == "v$project_version" ]] \
    || fail "VERSION $VERSION does not match Directory.Build.props ($project_version)."

if git rev-parse -q --verify "refs/tags/$VERSION" >/dev/null; then
    $PUSH || fail "Local tag $VERSION already exists."
    git tag -v "$VERSION" >/dev/null
    [[ "$(git rev-list -n 1 "$VERSION")" == "$(git rev-parse HEAD)" ]] \
        || fail "The existing tag does not point at HEAD."
    [[ -z "$(git ls-remote --tags origin "refs/tags/$VERSION")" ]] \
        || fail "Remote tag $VERSION already exists."
    git push origin "$VERSION"
    exit 0
fi
if [[ -n "$(git ls-remote --tags origin "refs/tags/$VERSION")" ]]; then
    fail "Remote tag $VERSION already exists."
fi

signing_key="$(git config --get user.signingkey || true)"
[[ -n "$signing_key" ]] || fail "Set git user.signingkey to a full GPG fingerprint."
gpg --list-secret-keys "$signing_key" >/dev/null 2>&1 \
    || fail "No secret GPG key matches $signing_key."

git tag -s "$VERSION" -u "$signing_key" -m "SealForge $VERSION"
git tag -v "$VERSION" >/dev/null
[[ "$(git rev-list -n 1 "$VERSION")" == "$(git rev-parse HEAD)" ]] \
    || fail "The signed tag does not point at HEAD."

printf 'Created signed tag %s at %s\n' "$VERSION" "$(git rev-parse --short HEAD)"
if $PUSH; then
    git push origin "$VERSION"
else
    printf 'Push it with: git push origin %s\n' "$VERSION"
fi
