#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge one-command installer
# curl -fsSL https://raw.githubusercontent.com/semihkiroglu/SealForge/main/install.sh | bash

readonly SCRIPT_NAME="${0##*/}"
readonly REPO_URL="https://raw.githubusercontent.com/semihkiroglu/SealForge/main"

# --- helpers ---

err() { printf '\033[31mERROR:\033[0m %s\n' "$*" >&2; exit 1; }
warn() { printf '\033[33mWARN:\033[0m  %s\n' "$*" >&2; }
info() { printf '\033[36mINFO:\033[0m  %s\n' "$*"; }
ok()   { printf '\033[32mOK:\033[0m    %s\n' "$*"; }
dim()  { printf '\033[2m%s\033[0m\n' "$*"; }

usage() {
    cat <<EOF
SealForge installer — one-command deployment via Docker Compose.

Usage:
  curl -fsSL ${REPO_URL}/install.sh | bash

Options:
  --dry-run       Print what would happen without making changes.
  --yes           Accept all defaults non-interactively (no USB).
  --no-usb        Skip USB token hotplug chain even in interactive mode.
  --help, -h      Show this help.

The installer asks two interactive questions unless --yes is passed:
  1. USB token support (udev + systemd hotplug chain)
  2. Env-based token configuration (optional certificate thumbprint, slot, etc.)

No PIN, no password, no secret is ever collected or written to disk.
EOF
}

# --- preflight ---

check_command() {
    command -v "$1" >/dev/null 2>&1 || err "$1 is not installed or not on PATH"
}

check_linux() {
    local os
    os="$(uname -s)"
    [[ "$os" == "Linux" ]] || err "SealForge requires a Linux host (detected: $os)"
}

check_arch() {
    local arch
    arch="$(uname -m)"
    case "$arch" in
        x86_64|aarch64) ok "Architecture: $arch" ;;
        arm64) ok "Architecture: arm64 (aarch64)" ;;
        *) err "Unsupported architecture: $arch. SealForge supports x86_64 and arm64 only." ;;
    esac
}

check_docker() {
    check_command docker
    if ! docker info >/dev/null 2>&1; then
        err "Docker Engine is not running or the current user cannot access it.
  Fix: sudo usermod -aG docker \$USER && newgrp docker"
    fi
    ok "Docker Engine is running"
}

check_compose() {
    check_command docker
    local ver
    ver="$(docker compose version --short 2>/dev/null || true)"
    if [[ -z "$ver" ]]; then
        err "docker compose is not available. Docker Compose plugin v2.24.4+ required."
    fi
    local major minor
    major="${ver%%.*}"
    minor="${ver#*.}"
    minor="${minor%%.*}"
    if (( major < 2 )) || (( major == 2 && minor < 24 )); then
        err "docker compose v2.24.4+ required (detected: v$ver). Update Docker Engine."
    fi
    ok "docker compose v$ver"
}

needs_sudo_write() {
    # Return 0 if the path needs sudo to write (owner is root)
    local dir="$1"
    [[ -w "$dir" ]] && return 1
    return 0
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
        dim "[DRY-RUN] sudo $*"
        return 0
    fi
    sudo "$@"
}

# --- env config ---

prompt_env_config() {
    if [[ "$YES_MODE" == "true" ]]; then
        info "Non-interactive mode — skipping env-based token configuration."
        return 0
    fi

    echo ""
    info "Env-based token configuration (optional — press Enter to skip each)."
    dim "  These values are written into .env and read by the worker on startup."
    dim "  You can also configure tokens later via Admin → Tokens in the UI."
    dim "  PKCS11_MODULE is NOT asked — OpenSC is the default and works with most USB tokens."
    dim "  Only set a PKCS#11 module path if you use a vendor-specific module."
    echo ""

    read -r -p "  PKCS#11 Slot (leave empty for auto-detect): " slot
    read -r -p "  Certificate Label / CKA_LABEL: " cert_label
    read -r -p "  Certificate Thumbprint (SHA-1): " thumbprint
    read -r -p "  Vendor PKCS#11 extra libs — comma separated (optional): " extra_libs
    read -r -p "  Vendor PKCS#11 module path override (optional, OpenSC is the default): " vendor_module

    if [[ -n "$slot" || -n "$cert_label" || -n "$thumbprint" || -n "$extra_libs" || -n "$vendor_module" ]]; then
        echo ""
        info "Writing token configuration to .env ..."

        [[ -n "$slot" ]]          && run_cmd sed -i "s|^# PKCS11_SLOT=.*|PKCS11_SLOT=$slot|" .env
        [[ -n "$cert_label" ]]    && run_cmd sed -i "s|^# WORKER_CERT_LABEL=.*|WORKER_CERT_LABEL=$cert_label|" .env
        [[ -n "$thumbprint" ]]    && run_cmd sed -i "s|^# WORKER_CERT_THUMBPRINT=.*|WORKER_CERT_THUMBPRINT=$thumbprint|" .env
        [[ -n "$extra_libs" ]]    && run_cmd sed -i "s|^# PKCS11_EXTRA_LIBS=.*|PKCS11_EXTRA_LIBS=$extra_libs|" .env
        [[ -n "$vendor_module" ]] && run_cmd sed -i "s|^# PKCS11_MODULE=.*|PKCS11_MODULE=$vendor_module|" .env

        ok "Token configuration written."
    else
        info "All token fields skipped — you can configure a token later in the Admin UI."
    fi
}

# --- USB hotplug chain ---

install_usb_hotplug() {
    info "Installing USB hotplug chain (udev + systemd + helper) ..."

    local helper_src helper_dst rule_src rule_dst unit_src unit_dst
    helper_dst="/usr/local/libexec/sealforge/pcscd-hotplug-rescan"
    rule_dst="/etc/udev/rules.d/99-sealforge-token.rules"
    unit_dst="/etc/systemd/system/sealforge-pcscd-hotplug.service"
    project_dst="/etc/sealforge/pcscd-project"

    if dry_run; then
        dim "[DRY-RUN] Would install: $helper_dst, $rule_dst, $unit_dst"
        dim "[DRY-RUN] Would run: systemctl daemon-reload"
        dim "[DRY-RUN] Would enable: sealforge-pcscd-hotplug.service"
        return 0
    fi

    # Require sudo for system-level operations
    if [[ "$(id -u)" != "0" ]]; then
        info "USB hotplug chain requires root. sudo will be used."
    fi

    # Use the existing installer script from the repo
    local repo_installer="deploy/scripts/sealforge-hotplug-install.sh"

    if [[ -f "$repo_installer" ]]; then
        run_sudo_cmd bash "$repo_installer" install
    else
        # Fallback: inline install if repo script not found (curl|bash pipeline)
        local helper_content rule_content unit_content

        helper_content="$(curl -fsSL "${REPO_URL}/deploy/scripts/pcscd-hotplug-rescan" 2>/dev/null || true)"
        rule_content="$(curl -fsSL "${REPO_URL}/deploy/udev/99-sealforge-token.rules" 2>/dev/null || true)"
        unit_content="$(curl -fsSL "${REPO_URL}/deploy/systemd/sealforge-pcscd-hotplug.service" 2>/dev/null || true)"

        if [[ -z "$helper_content" || -z "$rule_content" || -z "$unit_content" ]]; then
            err "Could not download USB hotplug artifacts from ${REPO_URL}.
  If you cloned the repo locally, run: sudo bash deploy/scripts/sealforge-hotplug-install.sh install"
        fi

        run_sudo_cmd mkdir -p /usr/local/libexec/sealforge /etc/sealforge
        run_sudo_cmd tee "$helper_dst" <<<"$helper_content" >/dev/null
        run_sudo_cmd chmod 0750 "$helper_dst"
        run_sudo_cmd tee "$rule_dst" <<<"$rule_content" >/dev/null
        run_sudo_cmd chmod 0644 "$rule_dst"
        run_sudo_cmd tee "$unit_dst" <<<"$unit_content" >/dev/null
        run_sudo_cmd chmod 0644 "$unit_dst"
        run_sudo_cmd bash -c "printf '%s\n' sealforge | tee '$project_dst' >/dev/null"
        run_sudo_cmd chmod 0644 "$project_dst"

        run_sudo_cmd udevadm control --reload-rules
        run_sudo_cmd systemctl daemon-reload
    fi

    ok "USB hotplug chain installed."
    ok "  Helper: $helper_dst"
    ok "  Rule:   $rule_dst"
    ok "  Unit:   $unit_dst"

    info "The hotplug helper performs a bounded direct pcscd container restart."
    dim "  docker compose restart sealforge-pcscd is intentionally NOT used —"
    dim "  dependency propagation would also restart the signing worker."
}

run_usb_verification() {
    if dry_run; then
        dim "[DRY-RUN] Would run USB token verification smoke test."
        return 0
    fi

    info "Verifying USB token detection ..."

    local smoke_script="tests/ci/smoke-test-usb-token.sh"

    if [[ -f "$smoke_script" ]]; then
        if bash "$smoke_script" 2>&1; then
            ok "USB token verification passed."
        else
            warn "USB token verification had issues — check the output above."
            dim "  No USB token may be attached. Run manually: bash $smoke_script"
        fi
    else
        dim "  smoke-test-usb-token.sh not found (curl|bash pipeline)."
        dim "  Clone the repo and run: bash tests/ci/smoke-test-usb-token.sh"
    fi
}

# --- health check ---

health_check() {
    if dry_run; then
        dim "[DRY-RUN] Would check health endpoints."
        return 0
    fi

    info "Checking health endpoints ..."
    local max_wait=60
    local waited=0
    local interval=3

    while (( waited < max_wait )); do
        if curl -sk --max-time 5 "https://localhost/health" >/dev/null 2>&1; then
            ok "Web health check passed (https://localhost/health)"
            break
        fi
        sleep "$interval"
        waited=$(( waited + interval ))
        dim "  Waiting for web to become healthy ... (${waited}s/${max_wait}s)"
    done

    if (( waited >= max_wait )); then
        warn "Web health check timed out after ${max_wait}s."
        dim "  Check logs: docker compose logs sealforge-web"
    fi
}

# --- existing install detection ---

detect_existing() {
    local has_web=false
    if ! dry_run && docker compose ps --format '{{.Service}}' 2>/dev/null | grep -q 'sealforge-web'; then
        has_web=true
    fi
    if [[ "$has_web" == "true" ]]; then
        warn "Existing SealForge containers detected."
        info "Re-running the installer is safe (idempotent). Container state will be reconciled."
        echo ""
    fi

    if [[ -f .env ]]; then
        info ".env already exists — will not overwrite."
    fi
}

# --- main ---

main() {
    echo ""
    echo "  ╔══════════════════════════════════════════╗"
    echo "  ║        SealForge Installer              ║"
    echo "  ║  Self-Hosted Code Signing Platform      ║"
    echo "  ╚══════════════════════════════════════════╝"
    echo ""

    # ---- preflight ----
    info "Running preflight checks ..."
    check_linux
    check_arch
    check_docker
    check_compose

    if dry_run; then
        dim "Dry-run mode — no changes will be made."
    fi

    # ---- detect existing ----
    detect_existing

    # ---- .env ----
    if [[ ! -f .env ]]; then
        if [[ -f .env.example ]]; then
            run_cmd cp .env.example .env
            ok "Created .env from .env.example"
            dim "  INTERNAL_API_SECRET is auto-provisioned by sealforge-secret-init — no manual setup needed."
        else
            err ".env.example not found. Please clone the repo first."
        fi
    fi

    # ---- USB token support ----
    local usb_enabled=false
    if [[ "$NO_USB" == "true" ]]; then
        info "USB token support disabled (--no-usb)."
    elif [[ "$YES_MODE" == "true" ]]; then
        info "Non-interactive mode — USB token support disabled by default."
        dim "  Use --no-usb to be explicit; remove --yes for interactive prompts."
    else
        echo ""
        read -r -p "  Enable USB token hotplug support? [y/N]: " usb_choice
        case "$usb_choice" in
            [yY]|[yY][eE][sS])
                usb_enabled=true
                ;;
            *)
                usb_enabled=false
                info "USB token support skipped — base compose only."
                ;;
        esac
    fi

    # ---- env-based token config ----
    prompt_env_config

    # ---- docker compose up ----
    echo ""
    info "Starting SealForge via Docker Compose ..."

    local compose_files=("-f" "docker-compose.yml")
    if [[ "$usb_enabled" == "true" ]]; then
        compose_files+=("-f" "docker-compose.usb.yml")
    fi

    if dry_run; then
        local saved_ifs="$IFS"
        IFS=' '
        dim "[DRY-RUN] docker compose ${compose_files[*]} up -d --build"
        IFS="$saved_ifs"
    else
        docker compose "${compose_files[@]}" up -d --build
        ok "Docker Compose started."
    fi

    # ---- USB hotplug chain (if USB enabled) ----
    if [[ "$usb_enabled" == "true" ]]; then
        echo ""
        install_usb_hotplug

        # Wait for containers to be healthy before verification
        if ! dry_run; then
            sleep 10
        fi

        run_usb_verification
    fi

    # ---- health check ----
    echo ""
    health_check

    # ---- final message ----
    echo ""
    echo "  ┌──────────────────────────────────────────────────┐"
    echo "  │  SealForge installation complete!               │"
    echo "  │                                                  │"
    echo "  │  Web UI:    https://localhost                    │"
    echo "  │  Health:    https://localhost/health             │"
    echo "  │                                                  │"
    echo "  │  First-time setup code (shown once in logs):    │"
    echo "  │    docker compose logs sealforge-web \\          │"
    echo "  │      | grep 'setup code'                         │"
    echo "  │                                                  │"
    echo "  │  Uninstall:  curl -fsSL ${REPO_URL}/uninstall.sh | bash │"
    if [[ "$usb_enabled" == "true" ]]; then
    echo "  │                                                  │"
    echo "  │  USB token smoke test:                          │"
    echo "  │    bash tests/ci/smoke-test-usb-token.sh         │"
    fi
    echo "  └──────────────────────────────────────────────────┘"
    echo ""
}

# --- arg parsing ---

DRY_RUN=false
YES_MODE=false
NO_USB=false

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
        --no-usb)
            NO_USB=true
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
