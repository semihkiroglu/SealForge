#!/usr/bin/env bash
# Hermetic TUI pipe bootstrap test. No network or Docker access.
set -Eeuo pipefail

cd "$(dirname "$0")/../.."
bash -n bootstrap.sh
bash bootstrap.sh --help | grep -q 'SealForge one-command TUI launcher'

command -v script >/dev/null 2>&1 || { echo 'SKIP: util-linux script(1) required for interactive contract'; exit 0; }
command -v sudo >/dev/null 2>&1 || { echo 'SKIP: sudo required for root bootstrap contract'; exit 0; }

test_root="$(mktemp -d)"
trap 'sudo rm -rf -- "$test_root"' EXIT
mkdir -p "$test_root/bin"

cat > "$test_root/bin/git" <<'GIT'
#!/usr/bin/env bash
set -Eeuo pipefail
if [[ "${1:-}" == 'clone' ]]; then
    dest="${!#}"
    mkdir -p "$dest/.git"
    touch "$dest/docker-compose.yml"
    mkdir -p "$dest/scripts/installer"
    cat > "$dest/scripts/installer/sealforge-tui.sh" <<'TUI'
#!/usr/bin/env bash
[[ -t 0 ]] || { echo 'TUI_NO_TTY'; exit 8; }
printf 'TUI_TTY_OK args=%s\n' "$*"
TUI
elif [[ "${1:-}" == '-C' ]]; then
    case "${3:-}" in
        remote) printf 'https://github.com/SealForgeProject/sealforge.git\n' ;;
        branch) printf 'main\n' ;;
        status) : ;;
        pull) printf 'MOCK_FAST_FORWARD_OK\n' ;;
        *) exit 99 ;;
    esac
else
    exit 99
fi
GIT
chmod +x "$test_root/bin/git"

# sudo's secure_path is explicitly overridden inside env, not through sudo -E.
cmd="sudo env PATH='$test_root/bin:$PATH' SEALFORGE_BOOTSTRAP_SOURCE_DIR='$test_root/source' bash '$PWD/bootstrap.sh' --dry-run"
first="$(script -q -e -c "$cmd" /dev/null)"
grep -q 'TUI_TTY_OK args=--dry-run' <<< "$first"
second="$(script -q -e -c "$cmd" /dev/null)"
grep -q 'MOCK_FAST_FORWARD_OK' <<< "$second"
grep -q 'TUI_TTY_OK args=--dry-run' <<< "$second"

printf 'TUI pipe bootstrap contracts: PASS\n'
