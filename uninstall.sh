#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge uninstaller
# curl -fsSL https://raw.githubusercontent.com/semihkiroglu/SealForge/main/uninstall.sh | bash

readonly SCRIPT_NAME="${0##*/}"

# --- helpers ---

err() { printf '\033[31mERROR:\033[0m %s\n' "$*" >&2; exit 1; }
warn() { printf '\033[33mWARN:\033[0m  %s\n' "$*" >&2; }
info() { printf '\033[36mINFO:\033[0m  %s\n' "$*"; }
ok()   { printf '\033[32mOK:\033[0m    %s\n' "$*"; }
dim()  { printf '\033[2m%s\033[0m\n' "$*"; }

usage() {
    cat <<EOF
SealForge uninstaller — stops containers and removes host-level artifacts.

Usage:
  curl -fsSL https://raw.githubusercontent.com/semihkiroglu/SealForge/main/uninstall.sh | bash

Options:
  --dry-run       Print what would happen without making changes.
  --yes           Accept all defaults non-interactively (keep DB volume).
  --keep-data     Keep PostgreSQL volume (default).
  --remove-data   Also remove the pgdata Docker volume (CAUTION: destroys all data).
  --help, -h      Show this help.
EOF
}

dry_run() {
    [[ "$DRY_RUN" == "true" ]]
}

run_cmd() {
    if dry_run; then
        local saved_ifs="$IFS"
        IFS=' '
        dim "[DRY-RUN] $*"
        IFS="$saved_ifs"
        return 0
    fi
    "$@"
}

run_sudo_cmd() {
    if dry_run; then
        local saved_ifs="$IFS"
        IFS=' '
        dim "[DRY-RUN] sudo $*"
        IFS="$saved_ifs"
        return 0
    fi
    sudo "$@"
}

# --- compose down ---

compose_down() {
    info "Stopping SealForge containers via Docker Compose ..."

    local compose_files=("-f" "docker-compose.yml")
    [[ -f "docker-compose.usb.yml" ]] && compose_files+=("-f" "docker-compose.usb.yml")

    run_cmd docker compose "${compose_files[@]}" down

    ok "Containers stopped and removed."
}

# --- volume removal ---

prompt_remove_volumes() {
    if [[ "$REMOVE_DATA" == "true" ]]; then
        info "--remove-data specified — will remove pgdata volume."
        warn "This destroys the PostgreSQL database. Certificates, tokens, and audit records will be lost."
        echo ""
        if [[ "$YES_MODE" != "true" ]]; then
            read -r -p "  Type 'DESTROY' to confirm data removal: " confirm
            if [[ "$confirm" != "DESTROY" ]]; then
                info "Data removal cancelled. pgdata volume will be kept."
                REMOVE_DATA=false
            fi
        fi
        echo ""
    else
        info "Keeping PostgreSQL volume (pgdata). Use --remove-data to delete it."
    fi

    if [[ "$REMOVE_DATA" == "true" ]]; then
        if dry_run; then
            dim "[DRY-RUN] Would remove Docker volumes: pgdata artifacts app-secrets pin-store ca-store pcscd-socket nginx-local-certs"
        else
            local vols
            vols="$(docker volume ls --format '{{.Name}}' | grep -E 'sealforge_(pgdata|artifacts|app-secrets|pin-store|ca-store|pcscd-socket|nginx-local-certs)' || true)"
            if [[ -n "$vols" ]]; then
                while IFS= read -r vol; do
                    run_cmd docker volume rm "$vol"
                    ok "Removed volume: $vol"
                done <<<"$vols"
            fi
        fi
    fi
}

# --- USB hotplug chain removal ---

remove_usb_hotplug() {
    local installer="deploy/scripts/sealforge-hotplug-install.sh"

    if [[ -x "$installer" ]]; then
        info "Removing USB hotplug chain (udev + systemd + helper) ..."
        run_sudo_cmd bash "$installer" uninstall
        ok "USB hotplug chain removed."
    else
        # Fallback: inline removal
        local helper_dst="/usr/local/libexec/sealforge/pcscd-hotplug-rescan"
        local rule_dst="/etc/udev/rules.d/99-sealforge-token.rules"
        local unit_dst="/etc/systemd/system/sealforge-pcscd-hotplug.service"
        local project_dst="/etc/sealforge/pcscd-project"
        local removed=()

        [[ -f "$helper_dst" ]] && { run_sudo_cmd rm -f "$helper_dst"; removed+=("$helper_dst"); }
        [[ -f "$rule_dst" ]]   && { run_sudo_cmd rm -f "$rule_dst";   removed+=("$rule_dst"); }
        [[ -f "$unit_dst" ]]   && { run_sudo_cmd rm -f "$unit_dst";   removed+=("$unit_dst"); }
        [[ -f "$project_dst" ]] && { run_sudo_cmd rm -f "$project_dst"; removed+=("$project_dst"); }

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

# --- .env backup and removal ---

backup_env() {
    if [[ -f ".env" ]]; then
        if dry_run; then
            dim "[DRY-RUN] Would back up .env → .env.bak"
        else
            run_cmd cp .env .env.bak
            ok "Backed up .env → .env.bak"
        fi
    else
        dim ".env not found — nothing to back up."
    fi
}

remove_env() {
    if [[ -f ".env" ]]; then
        run_cmd rm -f .env
        ok "Removed .env (keep .env.bak for reference)."
    fi
}

# --- removal report ---

removal_report() {
    echo ""
    echo "  ┌──────────────────────────────────────────────────┐"
    echo "  │  SealForge uninstall complete.                  │"
    echo "  │                                                  │"
    echo "  │  Containers:     stopped and removed             │"
    if [[ "$REMOVE_DATA" == "true" ]]; then
    echo "  │  Database volume: removed                        │"
    else
    echo "  │  Database volume: kept (pgdata)                  │"
    fi
    echo "  │  .env file:      backed up to .env.bak           │"
    if [[ -f ".env.bak" ]]; then
    echo "  │  Previous config: .env.bak is available          │"
    fi
    echo "  │                                                  │"
    echo "  │  To reinstall later:                             │"
    echo "  │    curl -fsSL https://raw.githubusercontent.com/semihkiroglu/SealForge/main/install.sh | bash │"
    echo "  └──────────────────────────────────────────────────┘"
    echo ""
}

# --- main ---

main() {
    echo ""
    echo "  ╔══════════════════════════════════════════╗"
    echo "  ║       SealForge Uninstaller             ║"
    echo "  ╚══════════════════════════════════════════╝"
    echo ""

    if dry_run; then
        dim "Dry-run mode — no changes will be made."
        echo ""
    fi

    # 1. Stop containers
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

# --- arg parsing ---

DRY_RUN=false
YES_MODE=false
REMOVE_DATA=false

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
            shift
            ;;
        --remove-data)
            REMOVE_DATA=true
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

main
