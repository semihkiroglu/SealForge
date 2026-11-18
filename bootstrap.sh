#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# Convenience bootstrap for the interactive SealForge terminal installer.
# This is NOT the signed-release installation path. See docs/installation.md.
readonly REPOSITORY='https://github.com/SealForgeProject/sealforge.git'
readonly BRANCH='main'
readonly SOURCE_DIR="${SEALFORGE_BOOTSTRAP_SOURCE_DIR:-/opt/sealforge-tui-source}"

usage() {
    cat <<'USAGE'
SealForge one-command TUI launcher (Linux).

Downloads or updates a local copy of the public source repository, then
opens its interactive installation and management menu. Requires root,
git, and an interactive terminal. Docker prerequisites are handled by
the TUI.

Usage:
  curl -fsSL https://raw.githubusercontent.com/SealForgeProject/sealforge/main/bootstrap.sh | sudo bash

Optional arguments are passed to scripts/installer/sealforge-tui.sh (e.g. --dir PATH).

Security: this convenience flow executes code from the moving main branch;
it does not authenticate a signed release. For verified production
installation, see docs/installation.md in the project repository.
USAGE
}

fail() { printf 'SealForge bootstrap: ERROR: %s\n' "$*" >&2; exit 1; }

if [[ "${1:-}" == '--help' || "${1:-}" == '-h' ]]; then
    usage
    exit 0
fi

[[ "$(uname -s)" == 'Linux' ]] || fail 'A Linux host is required.'
(( EUID == 0 )) || fail 'Run using sudo bash (the TUI manages Docker and root-owned deployment files).'
command -v git >/dev/null 2>&1 || fail 'git is required; install it before running the bootstrap.'
command -v bash >/dev/null 2>&1 || fail 'bash is required.'
[[ "$SOURCE_DIR" == /* && "$SOURCE_DIR" != '/' ]] || fail 'The source directory must be an absolute non-root path.'
[[ ! -L "$SOURCE_DIR" ]] || fail 'The source directory must not be a symbolic link.'
( : </dev/tty ) 2>/dev/null || fail 'An interactive terminal is required (use SSH -t or run in a terminal).'

if [[ -e "$SOURCE_DIR" ]]; then
    [[ -d "$SOURCE_DIR/.git" ]] || fail "Existing source path is not a Git checkout: $SOURCE_DIR"
    origin="$(git -C "$SOURCE_DIR" remote get-url origin 2>/dev/null)" \
        || fail "Cannot inspect source checkout: $SOURCE_DIR"
    [[ "$origin" == "$REPOSITORY" || "$origin" == "${REPOSITORY%.git}" ]] \
        || fail "Unexpected Git origin in $SOURCE_DIR: $origin"
    [[ "$(git -C "$SOURCE_DIR" branch --show-current)" == "$BRANCH" ]] \
        || fail "Existing checkout must be on branch $BRANCH; resolve it manually."
    [[ -z "$(git -C "$SOURCE_DIR" status --porcelain --untracked-files=all)" ]] \
        || fail "Existing checkout has local changes: $SOURCE_DIR"
    printf 'Updating SealForge source in %s ...\n' "$SOURCE_DIR"
    git -C "$SOURCE_DIR" pull --ff-only origin "$BRANCH" \
        || fail 'Could not safely fast-forward the source checkout.'
else
    printf 'Fetching SealForge source into %s ...\n' "$SOURCE_DIR"
    mkdir -p "$(dirname "$SOURCE_DIR")"
    git clone --depth 1 --branch "$BRANCH" -- "$REPOSITORY" "$SOURCE_DIR" \
        || fail 'Could not clone the public SealForge repository.'
fi

[[ -f "$SOURCE_DIR/docker-compose.yml" && -f "$SOURCE_DIR/scripts/installer/sealforge-tui.sh" ]] \
    || fail 'Source checkout lacks the Docker Compose files or the TUI.'

printf 'Opening SealForge TUI ...\n'
# The shell running this script received its stdin from curl. Reattach stdin
# to the controlling terminal before opening the interactive TUI.
exec bash "$SOURCE_DIR/scripts/installer/sealforge-tui.sh" "$@" </dev/tty
