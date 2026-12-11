#!/usr/bin/env bash
# One-command signed source release. The only manual inputs are the GPG and
# minisign passphrases; keys stay outside the repository and CI.
set -Eeuo pipefail
IFS=$'\n\t'

usage() {
    cat <<'EOF'
Usage: SEALFORGE_SIGNING_KEY=/path/to/sealforge-release.key scripts/release.sh VERSION [--no-upload]

VERSION must be a strict v-prefixed semver tag. The worktree must be clean and
HEAD must match origin/main. The flow:

  1. creates and verifies an annotated GPG-signed tag;
  2. builds the signed release bundle locally with the minisign key;
  3. pushes the tag and waits for the tag-triggered CI/release workflow;
  4. creates the GitHub Release and uploads the signed assets.

  --no-upload   Stop after the CI run; do not create the GitHub Release.
EOF
}

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd "$ROOT"

VERSION="${1:-}"
UPLOAD=true
case "${2:-}" in
    "") ;;
    --no-upload) UPLOAD=false ;;
    -h|--help) usage; exit 0 ;;
    *) printf 'ERROR: unknown option: %s\n' "$2" >&2; exit 2 ;;
esac
if [[ -z "$VERSION" || "$VERSION" == "--help" ]]; then
    usage >&2
    exit 2
fi

fail() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ "$VERSION" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] \
    || fail "VERSION must look like v1.2.3 or v1.2.3-rc.1."

SIGNING_KEY="${SEALFORGE_SIGNING_KEY:-}"
[[ -n "$SIGNING_KEY" ]] \
    || fail "Set SEALFORGE_SIGNING_KEY to the offline minisign private key path."
[[ -r "$SIGNING_KEY" ]] || fail "The minisign private key is not readable: $SIGNING_KEY"
SIGNING_PUBLIC_KEY="${SEALFORGE_SIGNING_PUBLIC_KEY:-}"
if [[ -z "$SIGNING_PUBLIC_KEY" ]]; then
    candidate="${SIGNING_KEY%.key}.pub"
    [[ -r "$candidate" ]] && SIGNING_PUBLIC_KEY="$candidate"
fi
[[ -n "$SIGNING_PUBLIC_KEY" && -r "$SIGNING_PUBLIC_KEY" ]] \
    || fail "Set SEALFORGE_SIGNING_PUBLIC_KEY to the minisign public key path."
for tool in git gpg minisign gh python3; do
    command -v "$tool" >/dev/null 2>&1 || fail "$tool is required."
done
gh auth status >/dev/null 2>&1 || fail "Authenticate gh before creating a release."

[[ -z "$(git status --porcelain --untracked-files=all)" ]] \
    || fail "The worktree must be clean."
git fetch --quiet origin main
[[ "$(git rev-parse --abbrev-ref HEAD)" == "main" ]] \
    || fail "Release from main."
[[ "$(git rev-parse HEAD)" == "$(git rev-parse origin/main)" ]] \
    || fail "HEAD must match origin/main."

project_version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)"
[[ "$VERSION" == "v$project_version" ]] \
    || fail "VERSION $VERSION does not match Directory.Build.props ($project_version)."

signing_key="$(git config --get user.signingkey || true)"
[[ "$signing_key" =~ ^[0-9A-Fa-f]{40}$ ]] \
    || fail "git user.signingkey must be the full 40-character GPG fingerprint."
gpg --list-secret-keys "$signing_key" >/dev/null 2>&1 \
    || fail "No secret GPG key matches $signing_key."

tag_created=false
pushed=false
cleanup_on_error() {
    if $tag_created && ! $pushed; then
        git tag -d "$VERSION" >/dev/null 2>&1 || true
    fi
}
trap cleanup_on_error ERR

"$ROOT/scripts/create-release-tag.sh" "$VERSION"
tag_created=true

bash tests/ci/build-release.sh \
    --version "$VERSION" \
    --signing-key "$SIGNING_KEY" \
    --signing-public-key "$SIGNING_PUBLIC_KEY" \
    --tag-signer-fingerprint "$signing_key" \
    --output-dir "$ROOT/dist/release"

git push origin "$VERSION"
pushed=true

run_id=""
for _ in $(seq 1 30); do
    run_id="$(gh run list \
        --workflow release.yml \
        --commit "$(git rev-parse HEAD)" \
        --limit 1 \
        --json databaseId \
        --jq '.[0].databaseId // empty')"
    [[ -n "$run_id" ]] && break
    sleep 2
done
[[ -n "$run_id" ]] || fail "No release workflow run appeared for $VERSION."
gh run watch "$run_id" --exit-status

if ! $UPLOAD; then
    printf 'CI passed. Signed assets are in %s/dist/release\n' "$ROOT"
    exit 0
fi

release_files=(
    "$ROOT/dist/release/sealforge-$VERSION.tar.gz"
    "$ROOT/dist/release/install-manifest.sha256"
    "$ROOT/dist/release/install-manifest.sha256.minisig"
    "$ROOT/dist/release/bootstrap.sh"
    "$ROOT/dist/release/bootstrap.sh.sha256"
)
for file in "${release_files[@]}"; do
    [[ -s "$file" ]] || fail "Missing release asset: $file"
done

gh release create "$VERSION" \
    --verify-tag \
    --latest \
    --title "SealForge $VERSION" \
    --generate-notes \
    "${release_files[@]}"

printf 'Published SealForge %s: %s\n' "$VERSION" \
    "$(gh repo view --json url --jq .url)/releases/tag/$VERSION"
