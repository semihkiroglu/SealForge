#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge uninstaller — label-scoped, state-aware
#
# Reads install state from /etc/sealforge/install-state for project name
# and volume selection. Volumes are selected by Docker Compose labels,
# not unanchored name regex.

readonly INSTALL_STATE_DIR="${SEALFORGE_INSTALL_STATE_DIR:-/etc/sealforge}"
readonly INSTALL_STATE_FILE="${SEALFORGE_INSTALL_STATE_FILE:-${INSTALL_STATE_DIR}/install-state}"
readonly RELEASE_ROOT_BASE="${SEALFORGE_RELEASE_ROOT:-/opt/sealforge/releases}"

# --- helpers -----------------------------------------------------------

err() { printf '\033[31mERROR:\033[0m %s\n' "$*" >&2; exit 1; }
warn() { printf '\033[33mWARN:\033[0m  %s\n' "$*" >&2; }
info() { printf '\033[36mINFO:\033[0m  %s\n' "$*"; }
ok()   { printf '\033[32mOK:\033[0m    %s\n' "$*"; }
dim()  { printf '\033[2m%s\n' "$*"; }

usage() {
    cat <<EOF
SealForge uninstaller — stops containers and removes host-level artifacts.

Usage:
  bash uninstall.sh

Options:
  --dry-run            Print what would happen without making changes.
  --yes                Accept all defaults non-interactively.
  --keep-data          Keep all data volumes (default).
  --remove-data        Remove only the PostgreSQL volume (pgdata).
  --remove-all-data    Remove ALL SealForge volumes (pgdata, artifacts, app-secrets,
                       pin-store, ca-store, pcscd-socket, nginx-local-certs).
                       CAUTION: destroys all persistent data.
  --remove-env-bak     Also remove the root-owned .env backup kept outside the
                       release root (under /etc/sealforge/env-backups).
  --help, -h           Show this help.
EOF
}

dry_run() { [[ "${DRY_RUN:-false}" == "true" ]]; }

run_cmd() {
    if dry_run; then
        dim "[DRY-RUN] $*"
        return 0
    fi
    "$@"
}

run_sudo_cmd() {
    if dry_run; then
        dim "[DRY-RUN] sudo $*"
        return 0
    fi
    sudo "$@"
}

# --- load install state ------------------------------------------------

# Safe parser: reads key=value lines from install state file without sourcing.
# Only allowed keys are read; everything else is ignored.
parse_state_value() {
    local state_file="$1"
    local key="$2"
    python3 - "$state_file" "$key" <<'PY'
import sys
from pathlib import Path

state_file, wanted = sys.argv[1:]
matches = []
for raw in Path(state_file).read_text(encoding="utf-8").splitlines():
    if raw.startswith(wanted + "="):
        value = raw.split("=", 1)[1].strip()
        if any(ord(char) < 0x20 or ord(char) == 0x7F for char in value):
            raise SystemExit(f"state value contains control characters: {wanted}")
        matches.append(value)
if len(matches) > 1:
    raise SystemExit(f"duplicate state key: {wanted}")
print(matches[0] if matches else "")
PY
}

verify_regular_root_owned() {
    local file="$1"
    local label="$2"
    local owner mode
    [[ -f "$file" && ! -L "$file" ]] || err "$label is missing, not regular, or symlinked: $file"
    owner="$(stat -c '%u:%g' "$file" 2>/dev/null || true)"
    mode="$(stat -c '%a' "$file" 2>/dev/null || true)"
    [[ "${owner%%:*}" == "0" ]] || err "$label is not root-owned: $file (owner=$owner)"
    [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read mode for $label: $file"
    (( (8#$mode & 0022) == 0 )) || err "$label is writable by group or other: $file (mode=$mode)"
}

verify_install_root() {
    local current="$INSTALL_ROOT"
    local owner mode

    [[ "$RELEASE_ROOT_BASE" == /* && "$RELEASE_ROOT_BASE" != / ]] \
        || err "Configured release root must be an absolute non-root path: $RELEASE_ROOT_BASE"
    [[ "$RELEASE_ROOT_BASE" != /tmp/* && "$RELEASE_ROOT_BASE" != /var/tmp/* ]] \
        || err "Configured release root must never be temporary: $RELEASE_ROOT_BASE"
    [[ "$INSTALL_ROOT" == "$RELEASE_ROOT_BASE"/* ]] \
        || err "INSTALL_ROOT is outside the configured release root: $INSTALL_ROOT"
    [[ "$INSTALL_ROOT" != /tmp/* && "$INSTALL_ROOT" != /var/tmp/* ]] \
        || err "INSTALL_ROOT must never be under a temporary directory."
    [[ ! -L "$INSTALL_ROOT" && -d "$INSTALL_ROOT" ]] \
        || err "INSTALL_ROOT is missing or symlinked: $INSTALL_ROOT"

    while :; do
        [[ ! -L "$current" && -d "$current" ]] || err "INSTALL_ROOT path chain is missing or symlinked: $current"
        owner="$(stat -c '%u:%g' "$current" 2>/dev/null || true)"
        mode="$(stat -c '%a' "$current" 2>/dev/null || true)"
        [[ "${owner%%:*}" == "0" ]] || err "INSTALL_ROOT path is not root-owned: $current (owner=$owner)"
        [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read INSTALL_ROOT mode: $current"
        (( (8#$mode & 0022) == 0 )) || err "INSTALL_ROOT path is writable by group or other: $current (mode=$mode)"
        [[ "$current" == / ]] && break
        current="${current%/*}"
        [[ -n "$current" ]] || current=/
    done

    verify_regular_root_owned "$INSTALL_ROOT/docker-compose.yml" "release Compose file"
}

load_install_state() {
    if [[ -f "$INSTALL_STATE_FILE" ]]; then
        verify_regular_root_owned "$INSTALL_STATE_FILE" "install state"
        PROJECT_NAME="$(parse_state_value "$INSTALL_STATE_FILE" "PROJECT_NAME")" \
            || err "Could not parse PROJECT_NAME from install state."
        INSTALL_ROOT="$(parse_state_value "$INSTALL_STATE_FILE" "INSTALL_ROOT")" \
            || err "Could not parse INSTALL_ROOT from install state."
        ARTIFACT_SHA256="$(parse_state_value "$INSTALL_STATE_FILE" "ARTIFACT_SHA256")" \
            || err "Could not parse ARTIFACT_SHA256 from install state."
        HOTPLUG_HELPER_SHA256="$(parse_state_value "$INSTALL_STATE_FILE" "HOTPLUG_HELPER_SHA256")" \
            || err "Could not parse HOTPLUG_HELPER_SHA256 from install state."
        HOTPLUG_INSTALLER_SHA256="$(parse_state_value "$INSTALL_STATE_FILE" "HOTPLUG_INSTALLER_SHA256")" \
            || err "Could not parse HOTPLUG_INSTALLER_SHA256 from install state."

        if [[ -n "${PROJECT_NAME:-}" ]]; then
            [[ "$PROJECT_NAME" =~ ^[a-z0-9][a-z0-9_-]{0,62}$ ]] \
                || err "Install state contains an invalid Docker Compose project name."
            ok "Found install state: project=$PROJECT_NAME root=$INSTALL_ROOT"
        else
            PROJECT_NAME="sealforge"
            warn "Install state found but project name missing — using default."
        fi

        if [[ -z "${INSTALL_ROOT:-}" ]]; then
            err "Install state is missing INSTALL_ROOT — cannot safely uninstall.
  The install state file at $INSTALL_STATE_FILE is incomplete.
  Remove containers/volumes manually, then delete $INSTALL_STATE_FILE."
        fi

        [[ "$ARTIFACT_SHA256" =~ ^[0-9a-f]{64}$ ]] \
            || err "Install state has an invalid ARTIFACT_SHA256."
        [[ "$INSTALL_ROOT" == "$RELEASE_ROOT_BASE/$ARTIFACT_SHA256" ]] \
            || err "Install state root does not match its artifact digest."
        [[ "$HOTPLUG_HELPER_SHA256" == "none" || "$HOTPLUG_HELPER_SHA256" =~ ^[0-9a-f]{64}$ ]] \
            || err "Install state has an invalid HOTPLUG_HELPER_SHA256."
        [[ "$HOTPLUG_INSTALLER_SHA256" == "none" || "$HOTPLUG_INSTALLER_SHA256" =~ ^[0-9a-f]{64}$ ]] \
            || err "Install state has an invalid HOTPLUG_INSTALLER_SHA256."
        verify_install_root

        return 0
    fi

    err "No install state found at $INSTALL_STATE_FILE.
  The installation state file is required for safe uninstall.
  If the installation was done manually, remove containers and volumes by hand."
}

# `.env` backups live under the state directory, not inside the release root,
# because remove_release_root_and_state() deletes the artifact tree.
env_backup_dir() {
    printf '%s/env-backups\n' "$INSTALL_STATE_DIR"
}

env_backup_file() {
    [[ "${ARTIFACT_SHA256:-}" =~ ^[0-9a-f]{64}$ ]] || err "Cannot derive .env backup path without a valid artifact digest."
    printf '%s/%s.env.bak\n' "$(env_backup_dir)" "$ARTIFACT_SHA256"
}

protected_test() {
    if (( EUID == 0 )); then
        test "$@"
    else
        sudo test "$@"
    fi
}

protected_stat() {
    if (( EUID == 0 )); then
        stat "$@"
    else
        sudo stat "$@"
    fi
}

protected_realpath() {
    if (( EUID == 0 )); then
        realpath -e -- "$1"
    else
        sudo realpath -e -- "$1"
    fi
}

verify_state_directory_chain() {
    local path="$1"
    local current="$path"
    local owner mode

    while :; do
        if protected_test -L "$current" || ! protected_test -d "$current"; then
            err "Install state path is missing or symlinked: $current"
        fi
        owner="$(protected_stat -c '%u:%g' "$current" 2>/dev/null || true)"
        mode="$(protected_stat -c '%a' "$current" 2>/dev/null || true)"
        [[ "${owner%%:*}" == 0 ]] || err "Install state path is not root-owned: $current"
        [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read install state path mode: $current"
        (( (8#$mode & 0022) == 0 )) || err "Install state path is group/other writable: $current"
        [[ "$current" == / ]] && break
        current="${current%/*}"
        [[ -n "$current" ]] || current=/
    done
}

verify_env_backup_boundary() {
    local dir="$INSTALL_STATE_DIR"
    local root="$INSTALL_ROOT"
    [[ "$dir" == /* && "$dir" != / ]] || err "Install state directory must be an absolute non-root path: $dir"
    [[ "$dir" != /tmp/* && "$dir" != /var/tmp/* ]] || err "Install state directory must never be temporary: $dir"
    [[ "$root" == /* && "$root" != / ]] || err "Install root must be an absolute non-root path: $root"
    if protected_test -L "$dir" || ! protected_test -d "$dir"; then
        err "Install state directory is missing or symlinked: $dir"
    fi
    if protected_test -L "$root" || ! protected_test -d "$root"; then
        err "Install root is missing or symlinked: $root"
    fi

    local canonical_dir canonical_root
    canonical_dir="$(protected_realpath "$dir")" || err "Could not resolve install state directory: $dir"
    canonical_root="$(protected_realpath "$root")" || err "Could not resolve install root: $root"
    [[ "$canonical_dir" != "$canonical_root" ]] \
        || err ".env backup location must not equal the release root."
    [[ "$canonical_dir" != "$canonical_root"/* ]] \
        || err ".env backup location must be outside the release root."

    verify_state_directory_chain "$dir"
    local owner mode
    owner="$(protected_stat -c '%u:%g' "$dir" 2>/dev/null || true)"
    mode="$(protected_stat -c '%a' "$dir" 2>/dev/null || true)"
    [[ "${owner%%:*}" == 0 ]] || err "Install state directory is not root-owned: $dir"
    [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read install state directory mode: $dir"
    (( (8#$mode & 0022) == 0 )) || err "Install state directory is group/other writable: $dir"
}

backup_file_exists() {
    local file
    file="$(env_backup_file)"
    protected_test -f "$file" && ! protected_test -L "$file"
}

verify_env_backup_directory() {
    local dir
    dir="$(env_backup_dir)"
    if protected_test -L "$dir" || ! protected_test -d "$dir"; then
        err "Environment backup directory is missing or symlinked: $dir"
    fi
    local owner mode
    owner="$(protected_stat -c '%u:%g' "$dir" 2>/dev/null || true)"
    mode="$(protected_stat -c '%a' "$dir" 2>/dev/null || true)"
    [[ "${owner%%:*}" == 0 ]] || err "Environment backup directory is not root-owned: $dir"
    [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read environment backup directory mode: $dir"
    (( (8#$mode & 0022) == 0 )) || err "Environment backup directory is group/other writable: $dir"
}

# --- compose down ------------------------------------------------------

compose_down() {
    info "Stopping SealForge containers via Docker Compose ..."

    # Use absolute paths from verified install root — NEVER trust CWD (F1 fix)
    local compose_yml="$INSTALL_ROOT/docker-compose.yml"
    local compose_usb="$INSTALL_ROOT/docker-compose.usb.yml"

    local compose_files=("-f" "$compose_yml")
    if [[ -f "$compose_usb" ]]; then
        verify_regular_root_owned "$compose_usb" "release USB Compose file"
        compose_files+=("-f" "$compose_usb")
    fi

    local down_rc=0
    run_cmd docker compose --project-directory "$INSTALL_ROOT" -p "$PROJECT_NAME" "${compose_files[@]}" down 2>/dev/null || down_rc=$?

    # Verify all containers (including stopped ones) by Compose's project label.
    # A Docker verifier error is itself a hard failure; never turn it into an
    # empty success result with `|| true`.
    local remaining remaining_rc=0
    remaining="$(docker ps -a --filter "label=com.docker.compose.project=$PROJECT_NAME" --format '{{.Names}}' 2>/dev/null)" || remaining_rc=$?
    if (( remaining_rc != 0 )); then
        err "Could not verify label-scoped container removal (docker ps rc=$remaining_rc)."
    fi
    if [[ -n "$remaining" ]]; then
        err "Containers still present after compose down: $remaining
  Manual intervention required. Check: docker ps -a --filter label=com.docker.compose.project=$PROJECT_NAME"
    fi

    if (( down_rc != 0 )); then
        # The down error is advisory only when label-scoped verification proves
        # that no project container remains.
        warn "docker compose down returned exit code $down_rc, but no project containers remain."
    fi

    ok "Containers stopped and verified."
}

# --- volume removal (label-scoped, Finding 3 fix) ----------------------

# Get volumes owned by this project using Docker Compose labels.
# This replaces the old unanchored regex that matched foreign volumes.
get_project_volumes() {
    docker volume ls --format '{{.Name}}' --filter "label=com.docker.compose.project=$PROJECT_NAME" \
        || err "Could not enumerate label-scoped Docker volumes."
}

# Map volume names to their compose volume names via label
get_volume_label() {
    local vol_name="$1"
    docker volume inspect "$vol_name" --format '{{index .Labels "com.docker.compose.volume"}}' 2>/dev/null || echo "unknown"
}

# The 7 volume classes for SealForge
readonly ALL_VOLUME_CLASSES=(
    "pgdata"
    "artifacts"
    "app-secrets"
    "pin-store"
    "ca-store"
    "pcscd-socket"
    "nginx-local-certs"
)

prompt_remove_volumes() {
    local all_vols
    all_vols="$(get_project_volumes)"

    if [[ -z "$all_vols" ]]; then
        info "No SealForge volumes found."
        return 0
    fi

    # Show what's found
    info "SealForge volumes detected (project: $PROJECT_NAME):"
    while IFS= read -r vol; do
        local label
        label="$(get_volume_label "$vol")"
        dim "  - $vol (compose volume: $label)"
    done <<<"$all_vols"

    if [[ "${REMOVE_ALL_DATA:-false}" == "true" ]]; then
        warn "--remove-all-data specified — will remove ALL SealForge volumes."
        dim "  Volumes: ${ALL_VOLUME_CLASSES[*]}"
        echo ""
        if [[ "${YES_MODE:-false}" != "true" ]]; then
            read -r -p "  Type 'DESTROY' to confirm complete data removal: " confirm
            if [[ "$confirm" != "DESTROY" ]]; then
                info "Data removal cancelled. All volumes will be kept."
                REMOVE_ALL_DATA=false
                REMOVE_DATA=false
            fi
        fi
        echo ""
    elif [[ "${REMOVE_DATA:-false}" == "true" ]]; then
        info "--remove-data specified — will remove only pgdata volume."
        warn "This destroys the PostgreSQL database. Certificates, tokens, and audit records will be lost."
        echo ""
        if [[ "${YES_MODE:-false}" != "true" ]]; then
            read -r -p "  Type 'DESTROY' to confirm database removal: " confirm
            if [[ "$confirm" != "DESTROY" ]]; then
                info "Data removal cancelled. pgdata volume will be kept."
                REMOVE_DATA=false
            fi
        fi
        echo ""
    else
        info "Keeping all data volumes. Use --remove-data (pgdata only) or --remove-all-data (everything)."
    fi

    # Execute removal
    local removed=()
    local kept=()

    while IFS= read -r vol; do
        local label
        label="$(get_volume_label "$vol")"

        local should_remove=false
        if [[ "${REMOVE_ALL_DATA:-false}" == "true" ]]; then
            # Remove if it's any of our volume classes
            for vc in "${ALL_VOLUME_CLASSES[@]}"; do
                [[ "$label" == "$vc" ]] && should_remove=true && break
            done
        elif [[ "${REMOVE_DATA:-false}" == "true" && "$label" == "pgdata" ]]; then
            should_remove=true
        fi

        if [[ "$should_remove" == "true" ]]; then
            if dry_run; then
                dim "[DRY-RUN] Would remove volume: $vol"
                removed+=("$vol")
            else
                if docker volume rm "$vol" >/dev/null 2>&1; then
                    ok "Removed volume: $vol"
                    removed+=("$vol")
                else
                    warn "Failed to remove volume: $vol"
                    kept+=("$vol")
                fi
            fi
        else
            kept+=("$vol")
        fi
    done <<<"$all_vols"

    # Report
    echo ""
    if (( ${#removed[@]} > 0 )); then
        ok "Removed ${#removed[@]} volume(s):"
        local v
        for v in "${removed[@]}"; do
            dim "  - $v"
        done
    else
        info "No volumes were removed."
    fi

    if (( ${#kept[@]} > 0 )); then
        info "Kept ${#kept[@]} volume(s):"
        local v
        for v in "${kept[@]}"; do
            dim "  - $v"
        done
    fi
}

# --- USB hotplug chain removal -----------------------------------------

remove_usb_hotplug() {
    # Use verified install root — NEVER trust CWD (F1 fix)
    local installer="$INSTALL_ROOT/deploy/scripts/sealforge-hotplug-install.sh"
    local helper_source="$INSTALL_ROOT/deploy/scripts/pcscd-hotplug-rescan"

    if [[ "$HOTPLUG_INSTALLER_SHA256" != "none" || "$HOTPLUG_HELPER_SHA256" != "none" ]]; then
        [[ "$HOTPLUG_INSTALLER_SHA256" != "none" && "$HOTPLUG_HELPER_SHA256" != "none" ]] \
            || err "Install state has an incomplete hotplug digest pair; refusing cleanup."
        [[ -f "$installer" && -f "$helper_source" ]] \
            || err "Trusted hotplug release files are missing; refusing to execute or clean up unverified code."
        verify_regular_root_owned "$installer" "release hotplug installer"
        verify_regular_root_owned "$helper_source" "release hotplug helper"
        local installer_actual helper_actual
        installer_actual="$(sha256sum "$installer" | awk '{print $1}')"
        helper_actual="$(sha256sum "$helper_source" | awk '{print $1}')"
        [[ "$installer_actual" == "$HOTPLUG_INSTALLER_SHA256" ]] \
            || err "Release hotplug installer digest mismatch; refusing to execute it."
        [[ "$helper_actual" == "$HOTPLUG_HELPER_SHA256" ]] \
            || err "Release hotplug helper digest mismatch; refusing to execute it."

        info "Removing USB hotplug chain (udev + systemd + helper) ..."
        run_sudo_cmd bash "$installer" uninstall
        ok "USB hotplug chain removed."
    else
        # No trusted release helper digest is available. Remove only the known
        # absolute host paths; never execute an unverified script.
        warn "Trusted hotplug installer digest is absent; using fixed-path cleanup without executing release code."
        local helper_dst="/usr/local/libexec/sealforge/pcscd-hotplug-rescan"
        local rule_dst="/etc/udev/rules.d/99-sealforge-token.rules"
        local unit_dst="/etc/systemd/system/sealforge-pcscd-hotplug.service"
        local project_dst="${INSTALL_STATE_DIR}/pcscd-project"
        local removed=()

        [[ -f "$helper_dst" ]]  && { run_sudo_cmd rm -f "$helper_dst";  removed+=("$helper_dst"); }
        [[ -f "$rule_dst" ]]    && { run_sudo_cmd rm -f "$rule_dst";    removed+=("$rule_dst"); }
        [[ -f "$unit_dst" ]]    && { run_sudo_cmd rm -f "$unit_dst";    removed+=("$unit_dst"); }
        [[ -f "$project_dst" ]] && { run_sudo_cmd rm -f "$project_dst"; removed+=("$project_dst"); }

        run_sudo_cmd rmdir --ignore-fail-on-non-empty /usr/local/libexec/sealforge "$INSTALL_STATE_DIR" 2>/dev/null || true
        run_sudo_cmd udevadm control --reload-rules 2>/dev/null || true
        run_sudo_cmd systemctl daemon-reload 2>/dev/null || true

        if (( ${#removed[@]} > 0 )); then
            info "Removed ${#removed[@]} USB hotplug artifact(s):"
            local f
            for f in "${removed[@]}"; do
                dim "  - $f"
            done
        else
            dim "No USB hotplug artifacts found."
        fi
    fi
}

# --- .env handling -----------------------------------------------------

backup_env() {
    local env_file="$INSTALL_ROOT/.env"
    local backup_dir backup_file temp_file

    verify_env_backup_boundary
    backup_dir="$(env_backup_dir)"
    backup_file="$(env_backup_file)"
    if protected_test -f "$env_file" && ! protected_test -L "$env_file"; then
        if dry_run; then
            dim "[DRY-RUN] Would atomically move $env_file → $backup_file (root:root, mode 600)"
        else
            run_sudo_cmd install -d -o 0 -g 0 -m 0700 "$backup_dir"
            verify_env_backup_directory
            temp_file="$backup_dir/.env.bak.$$"
            run_sudo_cmd install -o 0 -g 0 -m 0600 "$env_file" "$temp_file"
            run_sudo_cmd mv -f -- "$temp_file" "$backup_file"
            verify_env_backup_directory
            ok "Backed up $env_file → $backup_file (root:root, mode 600)"
        fi
    else
        dim ".env not found at $INSTALL_ROOT — nothing to back up."
    fi
}

remove_env() {
    local env_file="$INSTALL_ROOT/.env"
    local backup_dir backup_file
    backup_dir="$(env_backup_dir)"
    backup_file="$(env_backup_file)"

    if protected_test -f "$env_file" && ! protected_test -L "$env_file"; then
        run_sudo_cmd rm -f "$env_file"
        ok "Removed $env_file"
    fi

    if [[ "${REMOVE_ENV_BAK:-false}" == "true" ]]; then
        if backup_file_exists; then
            run_sudo_cmd rm -f -- "$backup_file"
            ok "Removed environment backup: $backup_file"
        fi
        if ! dry_run; then
            run_sudo_cmd rmdir --ignore-fail-on-non-empty "$backup_dir" 2>/dev/null || true
        fi
    elif backup_file_exists; then
        info "Kept environment backup at $backup_file (use --remove-env-bak to delete it)."
    fi
}

remove_release_root_and_state() {
    verify_install_root
    info "Removing verified immutable release root ..."
    run_sudo_cmd rm -rf --one-file-system -- "$INSTALL_ROOT"
    run_sudo_cmd rm -f -- "$INSTALL_STATE_FILE"
    run_sudo_cmd rmdir --ignore-fail-on-non-empty "$RELEASE_ROOT_BASE" 2>/dev/null || true
    ok "Removed release root and install state."
}

# --- removal report (comprehensive, Finding 6 fix) ---------------------

removal_report() {
    echo ""
    echo "  ┌──────────────────────────────────────────────────┐"
    echo "  │  SealForge uninstall complete.                  │"
    echo "  │                                                  │"

    # Containers
    echo "  │  Containers:       stopped and removed           │"

    # Volumes — report based on actual state
    local remaining_vols
    if ! remaining_vols="$(get_project_volumes 2>/dev/null)"; then
        warn "Could not enumerate remaining project volumes; verify Docker state manually."
        remaining_vols="__enumeration_failed__"
    fi
    if [[ "$remaining_vols" == "__enumeration_failed__" ]]; then
        echo "  │  Volumes:          enumeration failed             │"
    elif [[ -n "$remaining_vols" ]]; then
        echo "  │  Remaining volumes:                              │"
        while IFS= read -r vol; do
            local label
            label="$(get_volume_label "$vol")"
            echo "  │    - $vol ($label)                     "
        done <<<"$remaining_vols"
    else
        echo "  │  Volumes:          all removed                   │"
    fi

    # .env backup — report the actual surviving location, outside the removed
    # release root, rather than checking a path that was just deleted.
    local backup_file
    backup_file="$(env_backup_file)"
    if backup_file_exists; then
        echo "  │  .env backup:       kept at $backup_file       │"
    else
        echo "  │  .env backup:       not present                 │"
    fi

    # Remaining surfaces
    echo "  │                                                  │"
    echo "  │  Remaining host surfaces (check manually):       │"
    echo "  │    - Docker images (docker image ls sealforge*)  │"
    echo "  │    - Build cache (docker builder prune)          │"
    echo "  │    - Checkout directory (if local install)       │"
    echo "  │    - /etc/sealforge/ (if not cleaned)            │"
    echo "  │    - /usr/local/libexec/sealforge/               │"
    echo "  │                                                  │"
    echo "  │  To reinstall later:                             │"
    echo "  │    github.com/SealForgeProject/sealforge         │"
    echo "  │    getsealforge.com                              │"
    echo "  └──────────────────────────────────────────────────┘"
    echo ""
}

# --- main --------------------------------------------------------------

main() {
    echo ""
    echo "  ╔══════════════════════════════════════════╗"
    echo "  ║       SealForge Uninstaller             ║"
    echo "  ╚══════════════════════════════════════════╝"
    echo ""

    umask 077

    if dry_run; then
        dim "Dry-run mode — no changes will be made."
        echo ""
    fi

    # 0. Load install state
    load_install_state
    verify_env_backup_boundary

    # 1. Stop containers
    echo ""
    compose_down

    # 2. Ask about data
    echo ""
    prompt_remove_volumes

    # 3. Remove USB hotplug chain (if present)
    echo ""
    remove_usb_hotplug

    # 4. Back up and remove .env
    echo ""
    backup_env
    remove_env

    # 5. Remove only the verified release root and state file
    echo ""
    remove_release_root_and_state

    # 6. Report
    removal_report
}

# --- arg parsing -------------------------------------------------------

DRY_RUN=false
YES_MODE=false
REMOVE_DATA=false
REMOVE_ALL_DATA=false
REMOVE_ENV_BAK=false

if [[ "${SEALFORGE_SOURCE_ONLY:-false}" != "true" ]]; then
    while [[ $# -gt 0 ]]; do
        case "$1" in
            --dry-run)
                DRY_RUN=true
                shift
                ;;
            --yes)
                YES_MODE=true
                shift
                ;;
            --keep-data)
                REMOVE_DATA=false
                REMOVE_ALL_DATA=false
                shift
                ;;
            --remove-data)
                REMOVE_DATA=true
                REMOVE_ALL_DATA=false
                shift
                ;;
            --remove-all-data)
                REMOVE_DATA=false
                REMOVE_ALL_DATA=true
                shift
                ;;
            --remove-env-bak)
                REMOVE_ENV_BAK=true
                shift
                ;;
            --help|-h)
                usage
                exit 0
                ;;
            *)
                err "Unknown option: $1 (use --help for usage)"
                ;;
        esac
    done

    # Mutual exclusion: --remove-all-data overrides --remove-data
    if [[ "${REMOVE_ALL_DATA:-false}" == "true" ]]; then
        REMOVE_DATA=false
    fi

    main
fi
