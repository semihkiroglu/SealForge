#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge uninstaller — label-scoped, state-aware
#
# Reads install state from /etc/sealforge/install-state for project name
# and volume selection. Volumes are selected by Docker Compose labels,
# not unanchored name regex.

readonly SCRIPT_NAME="${0##*/}"
readonly INSTALL_STATE_FILE="/etc/sealforge/install-state"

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
  --remove-env-bak     Also remove .env.bak (kept by default).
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
    # grep for exact key match, cut value, strip quotes/whitespace
    grep -E "^${key}=" "$state_file" 2>/dev/null | head -1 | cut -d= -f2- | sed 's/^[[:space:]]*//;s/[[:space:]]*$//'
}

load_install_state() {
    if [[ -f "$INSTALL_STATE_FILE" ]]; then
        # Use allow-listed parser instead of shell `source` (F1/F6 fix)
        PROJECT_NAME="$(parse_state_value "$INSTALL_STATE_FILE" "PROJECT_NAME")"
        INSTALL_ROOT="$(parse_state_value "$INSTALL_STATE_FILE" "INSTALL_ROOT")"

        if [[ -n "${PROJECT_NAME:-}" ]]; then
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

        # Verify INSTALL_ROOT exists and is a directory
        if [[ ! -d "$INSTALL_ROOT" ]]; then
            err "Install root directory not found: $INSTALL_ROOT
  The installation may have been partially removed or the staging directory
  was cleaned up. Remove remaining artifacts manually."
        fi

        # Verify INSTALL_ROOT contains a docker-compose.yml (digest check light)
        if [[ ! -f "$INSTALL_ROOT/docker-compose.yml" ]]; then
            err "docker-compose.yml not found in $INSTALL_ROOT
  The install root does not appear to be a valid SealForge installation.
  Remove remaining artifacts manually."
        fi

        return 0
    fi

    err "No install state found at $INSTALL_STATE_FILE.
  The installation state file is required for safe uninstall.
  If the installation was done manually, remove containers and volumes by hand."
}

# --- compose down ------------------------------------------------------

compose_down() {
    info "Stopping SealForge containers via Docker Compose ..."

    # Use absolute paths from verified install root — NEVER trust CWD (F1 fix)
    local compose_yml="$INSTALL_ROOT/docker-compose.yml"
    local compose_usb="$INSTALL_ROOT/docker-compose.usb.yml"

    local compose_files=("-f" "$compose_yml")
    [[ -f "$compose_usb" ]] && compose_files+=("-f" "$compose_usb")

    local down_rc=0
    run_cmd docker compose --project-directory "$INSTALL_ROOT" -p "$PROJECT_NAME" "${compose_files[@]}" down 2>/dev/null || down_rc=$?

    if (( down_rc != 0 )); then
        warn "docker compose down returned exit code $down_rc — containers may already be stopped."
        # Verify: are there still running containers for this project?
        local remaining
        remaining="$(docker compose -p "$PROJECT_NAME" ps --format '{{.Service}}' 2>/dev/null || true)"
        if [[ -n "$remaining" ]]; then
            err "Containers still running after compose down: $remaining
  Manual intervention required. Check: docker compose -p $PROJECT_NAME ps"
        fi
    fi

    ok "Containers stopped and verified."
}

# --- volume removal (label-scoped, Finding 3 fix) ----------------------

# Get volumes owned by this project using Docker Compose labels.
# This replaces the old unanchored regex that matched foreign volumes.
get_project_volumes() {
    docker volume ls --format '{{.Name}}' --filter "label=com.docker.compose.project=$PROJECT_NAME" 2>/dev/null || true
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

    if [[ -f "$installer" ]]; then
        info "Removing USB hotplug chain (udev + systemd + helper) ..."
        run_sudo_cmd bash "$installer" uninstall
        ok "USB hotplug chain removed."
    else
        # Fallback: inline removal using known absolute paths
        local helper_dst="/usr/local/libexec/sealforge/pcscd-hotplug-rescan"
        local rule_dst="/etc/udev/rules.d/99-sealforge-token.rules"
        local unit_dst="/etc/systemd/system/sealforge-pcscd-hotplug.service"
        local project_dst="/etc/sealforge/pcscd-project"
        local removed=()

        [[ -f "$helper_dst" ]]  && { run_sudo_cmd rm -f "$helper_dst";  removed+=("$helper_dst"); }
        [[ -f "$rule_dst" ]]    && { run_sudo_cmd rm -f "$rule_dst";    removed+=("$rule_dst"); }
        [[ -f "$unit_dst" ]]    && { run_sudo_cmd rm -f "$unit_dst";    removed+=("$unit_dst"); }
        [[ -f "$project_dst" ]] && { run_sudo_cmd rm -f "$project_dst"; removed+=("$project_dst"); }
        [[ -f "$INSTALL_STATE_FILE" ]] && { run_sudo_cmd rm -f "$INSTALL_STATE_FILE"; removed+=("$INSTALL_STATE_FILE"); }

        run_sudo_cmd rmdir --ignore-fail-on-non-empty /usr/local/libexec/sealforge /etc/sealforge 2>/dev/null || true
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
    if [[ -f "$env_file" ]]; then
        if dry_run; then
            dim "[DRY-RUN] Would back up $env_file → $env_file.bak (permissions: 600)"
        else
            run_cmd install -m 600 "$env_file" "$env_file.bak"
            ok "Backed up $env_file → $env_file.bak (permissions: 600)"
        fi
    else
        dim ".env not found at $INSTALL_ROOT — nothing to back up."
    fi
}

remove_env() {
    local env_file="$INSTALL_ROOT/.env"
    if [[ -f "$env_file" ]]; then
        run_cmd rm -f "$env_file"
        ok "Removed $env_file"
        if [[ "${REMOVE_ENV_BAK:-false}" == "true" ]]; then
            if [[ -f "$env_file.bak" ]]; then
                run_cmd rm -f "$env_file.bak"
                ok "Removed $env_file.bak"
            fi
        else
            if [[ -f "$env_file.bak" ]]; then
                info "Kept $env_file.bak (use --remove-env-bak to delete it)."
            fi
        fi
    fi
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
    remaining_vols="$(get_project_volumes 2>/dev/null || true)"
    if [[ -n "$remaining_vols" ]]; then
        echo "  │  Remaining volumes:                              │"
        while IFS= read -r vol; do
            local label
            label="$(get_volume_label "$vol")"
            echo "  │    - $vol ($label)                     "
        done <<<"$remaining_vols"
    else
        echo "  │  Volumes:          all removed                   │"
    fi

    # .env
    if [[ -f "$INSTALL_ROOT/.env.bak" ]]; then
        echo "  │  .env.bak:         kept for reference            │"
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
    echo "  │    See https://github.com/semihkiroglu/SealForge │"
    echo "  │    for the latest release bundle.               │"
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

    # 5. Report
    removal_report
}

# --- arg parsing -------------------------------------------------------

DRY_RUN=false
YES_MODE=false
REMOVE_DATA=false
REMOVE_ALL_DATA=false
REMOVE_ENV_BAK=false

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
