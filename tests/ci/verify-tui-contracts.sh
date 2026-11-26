#!/usr/bin/env bash
# Contract checks for sealforge-tui.sh: syntax, ENV/Compose coverage and
# non-destructive dry-run flows. Never contacts Docker Hub or changes the host.
set -Eeuo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."

bash -n scripts/installer/sealforge-tui.sh
bash scripts/installer/sealforge-tui.sh --self-test

# Preflight: check_port function must be removed (Docker Compose handles port conflicts).
grep -q '^check_port()' scripts/installer/sealforge-tui.sh && { echo "FAIL: check_port() still defined" >&2; exit 1; }
grep -q 'check_port' scripts/installer/sealforge-tui.sh && { echo "FAIL: check_port still referenced" >&2; exit 1; }

# Health probes: wait_health() and cmd_status() must build localhost /health
# URLs from the selected port.
count=$(grep -c 'local port="${VALUES\[SEALFORGE_HTTPS_PORT\]:-443}"' scripts/installer/sealforge-tui.sh)
[[ "$count" -eq 2 ]] || { echo "FAIL: expected 2 'local port=\"\${VALUES[SEALFORGE_HTTPS_PORT]:-443}\"' assignments (wait_health + cmd_status), found $count" >&2; exit 1; }
grep -q 'https://127.0.0.1:.*${port}/health' scripts/installer/sealforge-tui.sh || { echo "FAIL: no generated URL using \${port} for /health" >&2; exit 1; }

workdir="$(mktemp -d)"
trap 'rm -rf "$workdir"' EXIT

run_flow() {
    local name="$1"; shift
    local log="$workdir/$name.log"
    if ! "$@" >"$log" 2>&1; then
        echo "TUI flow failed: $name" >&2
        cat "$log" >&2
        return 1
    fi
}

# Local build flow.
printf 'install\nlocal\nlocal-self-signed\n\n\ny\nn\nn\ny\nquit\n' \
    | run_flow local-flow bash scripts/installer/sealforge-tui.sh --dry-run --dir "$workdir/local-flow"
[[ ! -e "$workdir/local-flow" ]] \
    || { echo "dry run created files: $workdir/local-flow" >&2; exit 1; }

# Docker Hub flow: tag + three 64-character digests; the preflight decides
# whether the published manifest covers the host platform.
digest_a="$(printf 'a%.0s' {1..64})"
digest_b="$(printf 'b%.0s' {1..64})"
digest_c="$(printf 'c%.0s' {1..64})"
printf 'install\nhub\nv1.2.3\n%s\n%s\n%s\nlocal-self-signed\n\n\ny\nn\nn\ny\nquit\n' \
    "$digest_a" "$digest_b" "$digest_c" \
    | run_flow hub-flow bash scripts/installer/sealforge-tui.sh --dry-run --dir "$workdir/hub-flow"
[[ ! -e "$workdir/hub-flow" ]] \
    || { echo "dry run created files: $workdir/hub-flow" >&2; exit 1; }

# Uninstall dry run must not touch a pre-existing deployment directory.
deploy="$workdir/uninstall-flow"
mkdir -p "$deploy"
printf 'PROJECT_NAME=sealforge-tui-contract-test\nSOURCE=local\nUSB=false\nHOTPLUG_INSTALLED=false\n' \
    >"$deploy/.sealforge-tui-state"
printf 'uninstall\ny\nall\nDESTROY\ny\nDELETE\nquit\n' \
    | run_flow uninstall-flow bash scripts/installer/sealforge-tui.sh --dry-run --dir "$deploy"
[[ -f "$deploy/.sealforge-tui-state" ]] \
    || { echo "dry-run uninstall removed the deployment directory" >&2; exit 1; }

echo "TUI contracts: PASS"
