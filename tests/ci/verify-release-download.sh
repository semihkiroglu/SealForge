#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
STAGING_DIR="$(mktemp -d "${TMPDIR:-/tmp}/sealforge-production-download.XXXXXX")"
# download_bundle() mode-normalizes the tree to root:docker, so the staging
# dir is no longer removable by the invoking user — clean it up as root.
trap 'sudo rm -rf -- "$STAGING_DIR"' EXIT

command -v docker >/dev/null 2>&1 || { printf '%s\n' 'ERROR: docker CLI is required.' >&2; exit 1; }
command -v python3 >/dev/null 2>&1 || { printf '%s\n' 'ERROR: python3 is required.' >&2; exit 1; }
command -v minisign >/dev/null 2>&1 || { printf '%s\n' 'ERROR: minisign is required.' >&2; exit 1; }
# GITHUB_TOKEN is optional: public releases download without it; set it only
# for private forks / mirrors. Passed to the installer via the environment.

# Do not override SEALFORGE_VERSION: this intentionally exercises the current
# installer's RELEASE_VERSION_DEFAULT against the real published release.
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$STAGING_DIR" <<'BASH'
set -Eeuo pipefail
root="$1"
staging="$2"
source "$root/install.sh"
DRY_RUN=false
download_bundle "$staging"
[[ "$RELEASE_BUNDLE_MODE" == "true" ]] || { printf '%s\n' 'bundle mode was not enabled' >&2; exit 1; }
docker compose --project-directory "$staging" config --quiet
printf 'PRODUCTION_DOWNLOAD_BUNDLE_RC=0\n'
BASH
