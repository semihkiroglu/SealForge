#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge terminal installer / manager.
#
# This is the operator-facing TUI for a single-host Docker Compose deployment.
# It manages the deployment .env, the Compose overlay selection, image source,
# status, logs and teardown. bootstrap.sh downloads and verifies the latest
# signed release before launching this manager.
#
# Usage:
#   sudo bash scripts/installer/sealforge-tui.sh
#   sudo bash scripts/installer/sealforge-tui.sh --dir /opt/sealforge
#   bash scripts/installer/sealforge-tui.sh --dry-run --dir ./sealforge-stack
#   bash scripts/installer/sealforge-tui.sh --self-test

readonly SCRIPT_PATH="$(readlink -f "${BASH_SOURCE[0]}")"
readonly SCRIPT_DIR="$(cd -- "$(dirname -- "$SCRIPT_PATH")/../.." && pwd -P)"
readonly DEFAULT_DEPLOY_DIR="/opt/sealforge"
readonly STATE_FILE_NAME=".sealforge-tui-state"
readonly ENV_FILE_NAME=".env"
readonly BACKUP_HELPER="$SCRIPT_DIR/scripts/installer/sealforge-backup.py"

DEPLOY_DIR="${SEALFORGE_TUI_DIR:-$DEFAULT_DEPLOY_DIR}"
DIR_EXPLICIT=false
[[ -n "${SEALFORGE_TUI_DIR:-}" ]] && DIR_EXPLICIT=true
DRY_RUN=false
SELF_TEST=false
TUI="plain"
DISTRO_ID="unknown"
DISTRO_LIKE=""
DISTRO_NAME="unknown"
ARCH="$(uname -m)"
PROJECT_NAME="sealforge"
SOURCE="local"
USB=false
HOTPLUG_INSTALLED=false
DB_SECRET_CHANGED=false
TLS_IMPORT_CERT=""
TLS_IMPORT_KEY=""

ENV_FILE=""
STATE_FILE=""
SOURCE_REAL=""
DEPLOY_REAL=""

ORIGINAL_ARGS=("$@")

declare -A VALUES=()

readonly ENV_KEYS=(
    POSTGRES_USER
    POSTGRES_PASSWORD
    WORKER_DB_PASSWORD
    APP_UID
    WORKER_MEM_LIMIT
    PKCS11_DIR
    TRUST_DIR
    SEALFORGE_PUBLIC_URL
    SEALFORGE_TLS_CERT_FILE
    SEALFORGE_TLS_KEY_FILE
    SEALFORGE_MAX_UPLOAD_SIZE
    SEALFORGE_IMAGE_VERSION
    SEALFORGE_WEB_IMAGE_DIGEST
    SEALFORGE_WORKER_IMAGE_DIGEST
    SEALFORGE_NGINX_IMAGE_DIGEST
    SEALFORGE_HTTPS_PORT
)

# --- output ------------------------------------------------------------

if [[ -t 1 && -z "${NO_COLOR:-}" ]]; then
    C_RED=$'\033[31m'; C_YELLOW=$'\033[33m'; C_CYAN=$'\033[36m'
    C_GREEN=$'\033[32m'; C_DIM=$'\033[2m'; C_RESET=$'\033[0m'
else
    C_RED=""; C_YELLOW=""; C_CYAN=""; C_GREEN=""; C_DIM=""; C_RESET=""
fi

err() { printf '%sERROR:%s %s\n' "$C_RED" "$C_RESET" "$*" >&2; }
warn() { printf '%sWARN:%s  %s\n' "$C_YELLOW" "$C_RESET" "$*" >&2; }
info() { printf '%sINFO:%s  %s\n' "$C_CYAN" "$C_RESET" "$*"; }
ok() { printf '%sOK:%s    %s\n' "$C_GREEN" "$C_RESET" "$*"; }
dim() { printf '%s%s%s\n' "$C_DIM" "$*" "$C_RESET"; }
die() { err "$*"; exit 1; }

usage() {
    cat <<EOF
SealForge TUI installer and manager.

Usage:
  sudo bash scripts/installer/sealforge-tui.sh [options]

Options:
  --dir PATH    Deployment directory (default: $DEFAULT_DEPLOY_DIR)
  --dry-run     Print planned actions without changing the host
  --self-test   Validate the script and its Compose/ENV coverage, then exit
  --help, -h    Show this help

The TUI manages:
  - install and reconfigure
  - every deployment .env input consumed by docker-compose*.yml
  - the managed TLS certificate store (PEM import, CSR, status)
  - the production (Docker Hub) and USB Compose overlays
  - status, health, logs and restarts
  - encrypted system backup and restore (requires age)
  - uninstall with keep-data, database-only or full data removal

It runs over an interactive terminal or SSH. When whiptail or dialog is
available it uses a full-screen TUI; otherwise it falls back to plain prompts.
EOF
}

# --- TUI ---------------------------------------------------------------

tui_msg() {
    local title="$1"; shift
    local text="$*"
    case "$TUI" in
        whiptail) whiptail --title "SealForge — $title" --scrolltext --msgbox "$text" 22 78 ;;
        dialog) dialog --title "SealForge — $title" --scrolltext --msgbox "$text" 22 78 ;;
        *) printf '\n== SealForge — %s ==\n%s\n\n' "$title" "$text" >&2 ;;
    esac
}

tui_yesno() {
    local title="$1"; shift
    local text="$*"
    case "$TUI" in
        whiptail) whiptail --title "SealForge — $title" --yesno "$text" 18 76 ;;
        dialog) dialog --title "SealForge — $title" --yesno "$text" 18 76 ;;
        *) local answer=""
           printf '\n== SealForge — %s ==\n%s\n[y/N]: ' "$title" "$text" >&2
           read -r answer || return 1
           [[ "$answer" =~ ^[Yy] ]] ;;
    esac
}

tui_input() {
    local title="$1" prompt="$2" default="${3:-}"
    local value=""
    case "$TUI" in
        whiptail) value=$(whiptail --title "SealForge — $title" --inputbox "$prompt" 12 78 "$default" 3>&1 1>&2 2>&3) || return 1 ;;
        dialog) value=$(dialog --title "SealForge — $title" --inputbox "$prompt" 12 78 "$default" 3>&1 1>&2 2>&3) || return 1 ;;
        *) printf '\n== SealForge — %s ==\n%s\n[%s]: ' "$title" "$prompt" "$default" >&2
           read -r value || return 1
           [[ -n "$value" ]] || value="$default" ;;
    esac
    printf '%s' "$value"
}

tui_password() {
    local title="$1" prompt="$2"
    local value=""
    case "$TUI" in
        whiptail) value=$(whiptail --title "SealForge — $title" --passwordbox "$prompt" 12 78 3>&1 1>&2 2>&3) || return 1 ;;
        dialog) value=$(dialog --title "SealForge — $title" --passwordbox "$prompt" 12 78 3>&1 1>&2 2>&3) || return 1 ;;
        *) printf '\n== SealForge — %s ==\n%s\n(value hidden): ' "$title" "$prompt" >&2
           read -rs value || return 1
           printf '\n' >&2 ;;
    esac
    printf '%s' "$value"
}

tui_menu() {
    local title="$1" prompt="$2"; shift 2
    local choice=""
    case "$TUI" in
        whiptail) choice=$(whiptail --title "SealForge — $title" --menu "$prompt" 24 84 16 "$@" 3>&1 1>&2 2>&3) || return 1 ;;
        dialog) choice=$(dialog --title "SealForge — $title" --menu "$prompt" 24 84 16 "$@" 3>&1 1>&2 2>&3) || return 1 ;;
        *) printf '\n== SealForge — %s ==\n%s\n' "$title" "$prompt" >&2
           local tag desc
           while (($# >= 2)); do
               tag="$1"; desc="$2"; shift 2
               printf '  %-22s %s\n' "$tag" "$desc" >&2
           done
           printf 'Choice: ' >&2
           read -r choice || return 1 ;;
    esac
    printf '%s' "$choice"
}

tui_text() {
    local title="$1" text="$2"
    local tmp
    tmp="$(mktemp)" || die "mktemp failed"
    printf '%s\n' "$text" >"$tmp"
    case "$TUI" in
        whiptail) whiptail --title "SealForge — $title" --scrolltext --textbox "$tmp" 24 100 ;;
        dialog) dialog --title "SealForge — $title" --textbox "$tmp" 24 100 ;;
        *) printf '\n== SealForge — %s ==\n%s\n' "$title" "$text" >&2 ;;
    esac
    rm -f "$tmp"
}

# --- platform ----------------------------------------------------------

detect_platform() {
    if [[ -r /etc/os-release ]]; then
        # shellcheck disable=SC1091
        . /etc/os-release
        DISTRO_ID="${ID:-unknown}"
        DISTRO_LIKE="${ID_LIKE:-}"
        DISTRO_NAME="${PRETTY_NAME:-${NAME:-$DISTRO_ID}}"
    fi
}

pkg_install() {
    local -a packages=("$@")
    ((${#packages[@]})) || return 0
    case "$DISTRO_ID:$DISTRO_LIKE" in
        debian:*|ubuntu:*|linuxmint:*|pop:*)
            apt-get update
            DEBIAN_FRONTEND=noninteractive apt-get install -y "${packages[@]}" ;;
        fedora:*|rhel:*|centos:*|rocky:*|almalinux:*)
            dnf install -y "${packages[@]}" ;;
        arch:*|manjaro:*|endeavouros:*)
            pacman -Sy --noconfirm "${packages[@]}" ;;
        opensuse*:*|sles:*|suse:*)
            zypper --non-interactive install "${packages[@]}" ;;
        alpine:*)
            apk add --no-cache "${packages[@]}" ;;
        *)
            return 1 ;;
    esac
}

install_tui_helper() {
    case "$DISTRO_ID" in
        debian|ubuntu|linuxmint|pop) pkg_install whiptail ;;
        fedora|rhel|centos|rocky|almalinux|opensuse*|sles|suse) pkg_install newt ;;
        arch|manjaro|endeavouros) pkg_install libnewt ;;
        alpine) pkg_install dialog ;;
        *) return 1 ;;
    esac
}

detect_tui() {
    if [[ -n "${SEALFORGE_TUI_ENGINE:-}" ]]; then
        TUI="$SEALFORGE_TUI_ENGINE"
        return
    fi
    if [[ "${TERM:-dumb}" == "dumb" || ! -t 0 || ! -t 1 ]]; then
        TUI="plain"
        return
    fi
    if command -v whiptail >/dev/null 2>&1; then
        TUI="whiptail"
    elif command -v dialog >/dev/null 2>&1; then
        TUI="dialog"
    else
        TUI="plain"
        if [[ "$DRY_RUN" == "true" ]]; then
            return
        fi
        printf '\nA full-screen TUI needs whiptail or dialog. Install the helper now? [y/N]: '
        local answer=""
        read -r answer || true
        if [[ "$answer" =~ ^[Yy]$ ]] && install_tui_helper; then
            if command -v whiptail >/dev/null 2>&1; then TUI="whiptail"
            elif command -v dialog >/dev/null 2>&1; then TUI="dialog"
            fi
        fi
    fi
}

version_ge() {
    local have="${1#v}" want="${2#v}"
    local -a have_parts want_parts
    local i have_part want_part
    IFS=. read -r -a have_parts <<<"$have"
    IFS=. read -r -a want_parts <<<"$want"
    for i in 0 1 2; do
        have_part="${have_parts[$i]:-0}"
        want_part="${want_parts[$i]:-0}"
        have_part="${have_part%%[!0-9]*}"
        want_part="${want_part%%[!0-9]*}"
        have_part="${have_part:-0}"
        want_part="${want_part:-0}"
        ((10#$have_part > 10#$want_part)) && return 0
        ((10#$have_part < 10#$want_part)) && return 1
    done
    return 0
}

compose_version() {
    local version=""
    version="$(docker compose version --short 2>/dev/null || true)"
    version="${version#v}"
    printf '%s' "$version"
}

ensure_docker() {
    if ! command -v docker >/dev/null 2>&1; then
        warn "Docker Engine is not installed."
        if [[ "$DRY_RUN" == "true" ]]; then
            warn "Dry run: skipping package installation."
            return 0
        fi
        if ! tui_yesno "Docker missing" "Install Docker Engine from the distribution repositories now?

This uses $DISTRO_NAME's package manager. If the package is unavailable or
older than Compose 2.24.4, install Docker Engine from the official Docker
repository and run this installer again."; then
            die "Docker Engine is required."
        fi
        case "$DISTRO_ID" in
            ubuntu|debian|linuxmint|pop)
                pkg_install docker.io docker-compose-v2 || pkg_install docker.io docker-compose-plugin || true ;;
            fedora|rhel|centos|rocky|almalinux)
                pkg_install docker docker-compose-plugin || true ;;
            arch|manjaro|endeavouros)
                pkg_install docker docker-compose || true ;;
            opensuse*|sles|suse)
                pkg_install docker docker-compose || true ;;
            alpine)
                pkg_install docker docker-cli-compose || true ;;
        esac
        command -v docker >/dev/null 2>&1 || die "Docker Engine installation failed. Install it from https://docs.docker.com/engine/install/ and retry."
    fi

    if ! docker info >/dev/null 2>&1; then
        if [[ "$DRY_RUN" == "true" ]]; then
            warn "Dry run: Docker Engine is not running; skipping service start."
            return 0
        fi
        if command -v systemctl >/dev/null 2>&1; then
            systemctl enable --now docker >/dev/null 2>&1 || true
        elif command -v rc-service >/dev/null 2>&1; then
            rc-update add docker default >/dev/null 2>&1 || true
            rc-service docker start >/dev/null 2>&1 || true
        fi
    fi
    docker info >/dev/null 2>&1 || die "Docker Engine is not running or is not accessible to root."

    local version
    version="$(compose_version)"
    [[ -n "$version" ]] || die "docker compose is not available. Install the Compose plugin and retry."
    version_ge "$version" "2.24.4" \
        || die "Docker Compose 2.24.4 or newer is required (found v$version). Upgrade Docker Engine/Compose and retry."
}

check_arch() {
    case "$ARCH" in
        x86_64|aarch64|arm64) ;;
        *) die "Unsupported architecture: $ARCH. SealForge supports x86_64 and arm64." ;;
    esac
}


check_project_collision() {
    [[ "$DRY_RUN" != "true" && ! -f "$STATE_FILE" ]] || return 0
    local volumes
    volumes="$(project_volumes)"
    [[ -n "$volumes" ]] || return 0
    tui_yesno "Existing project data" "Compose project '$PROJECT_NAME' already has volumes:

$volumes

Continuing reuses that existing data. Choose No to change the project name
under Advanced settings, or to remove the old deployment first." || return 1
}

preflight() {
    info "Checking host prerequisites ..."
    [[ "$(uname -s)" == "Linux" ]] || die "SealForge requires Linux."
    check_arch
    detect_platform
    ensure_docker
    [[ -f "$SCRIPT_DIR/docker-compose.yml" ]] \
        || die "docker-compose.yml is missing next to this script.
Run the TUI from a SealForge checkout or an extracted release bundle."
    local missing=()
    local command_name
    for command_name in curl openssl tar grep sed awk sort mktemp python3; do
        command -v "$command_name" >/dev/null 2>&1 || missing+=("$command_name")
    done
    ((${#missing[@]} == 0)) || die "Missing required command(s): ${missing[*]}"
    ok "Host: $DISTRO_NAME ($ARCH)"
    ok "Docker: $(docker version --format '{{.Server.Version}}' 2>/dev/null || echo unknown)"
    ok "Compose: v$(compose_version)"
}

# --- state and settings ------------------------------------------------

load_state() {
    [[ -f "$STATE_FILE" ]] || return 1
    if [[ "$DRY_RUN" != "true" ]] && ((EUID == 0)); then
        local state_owner state_mode
        state_owner="$(stat -c '%u' "$STATE_FILE" 2>/dev/null || true)"
        state_mode="$(stat -c '%a' "$STATE_FILE" 2>/dev/null || true)"
        [[ "$state_owner" == "0" ]] \
            || die "Refusing to load a state file not owned by root: $STATE_FILE"
        [[ "$state_mode" =~ ^[0-7]+$ ]] && (((8#$state_mode & 0077) == 0)) \
            || die "Refusing to load a state file accessible by group or other: $STATE_FILE"
    fi
    local line key value
    while IFS= read -r line; do
        [[ "$line" =~ ^([A-Z_]+)=(.*)$ ]] || continue
        key="${BASH_REMATCH[1]}"
        value="${BASH_REMATCH[2]}"
        case "$key" in
            PROJECT_NAME)
                if [[ "$value" =~ ^[a-z0-9][a-z0-9_-]{0,62}$ ]]; then
                    PROJECT_NAME="$value"
                fi ;;
            SOURCE)
                if [[ "$value" == "local" || "$value" == "hub" ]]; then
                    SOURCE="$value"
                fi ;;
            USB)
                if [[ "$value" == "true" ]]; then USB=true; else USB=false; fi ;;
            HOTPLUG_INSTALLED)
                if [[ "$value" == "true" ]]; then HOTPLUG_INSTALLED=true; else HOTPLUG_INSTALLED=false; fi ;;
        esac
    done <"$STATE_FILE"
    return 0
}

save_state() {
    if [[ "$DRY_RUN" == "true" ]]; then
        return 0
    fi
    umask 077
    local tmp
    tmp="$(mktemp "$STATE_FILE.tmp.XXXXXX")" || die "Could not create a temporary state file."
    {
        printf 'PROJECT_NAME=%s\n' "$PROJECT_NAME"
        printf 'SOURCE=%s\n' "$SOURCE"
        printf 'USB=%s\n' "$USB"
        printf 'HOTPLUG_INSTALLED=%s\n' "$HOTPLUG_INSTALLED"
    } >"$tmp"
    chmod 600 "$tmp"
    mv -f "$tmp" "$STATE_FILE"
}

is_env_key() {
    local candidate="$1" key
    for key in "${ENV_KEYS[@]}"; do
        [[ "$key" == "$candidate" ]] && return 0
    done
    return 1
}

load_env_file() {
    [[ -f "$ENV_FILE" ]] || return 0
    local line key value
    while IFS= read -r line || [[ -n "$line" ]]; do
        [[ "$line" =~ ^([A-Z_][A-Z0-9_]*)=(.*)$ ]] || continue
        key="${BASH_REMATCH[1]}"
        value="${BASH_REMATCH[2]}"
        is_env_key "$key" || continue
        if [[ "$value" == \'*\' && ${#value} -ge 2 ]]; then
            value="${value:1:${#value}-2}"
        elif [[ "$value" == \"*\" && ${#value} -ge 2 ]]; then
            value="${value:1:${#value}-2}"
        fi
        VALUES["$key"]="$value"
    done <"$ENV_FILE"
}

random_secret() {
    if command -v openssl >/dev/null 2>&1; then
        openssl rand -hex 24
    else
        od -An -N24 -tx1 /dev/urandom | tr -d ' \n'
    fi
}

default_value() {
    case "$1" in
        POSTGRES_USER) printf 'postgres' ;;
        POSTGRES_PASSWORD|WORKER_DB_PASSWORD) random_secret ;;
        APP_UID) printf '1654' ;;
        WORKER_MEM_LIMIT) printf '256m' ;;
        PKCS11_DIR) printf './pkcs11' ;;
        TRUST_DIR) printf './trust' ;;
        SEALFORGE_PUBLIC_URL)
            printf 'https://%s' "$(hostname -f 2>/dev/null || hostname 2>/dev/null || printf 'sealforge.local')" ;;
        SEALFORGE_TLS_CERT_FILE) printf '/etc/nginx/certs/fullchain.pem' ;;
        SEALFORGE_TLS_KEY_FILE) printf '/etc/nginx/certs/key.pem' ;;
        SEALFORGE_MAX_UPLOAD_SIZE) printf '1024' ;;
        SEALFORGE_IMAGE_VERSION) printf '' ;;
        SEALFORGE_WEB_IMAGE_DIGEST|SEALFORGE_WORKER_IMAGE_DIGEST|SEALFORGE_NGINX_IMAGE_DIGEST) printf '' ;;
        SEALFORGE_HTTPS_PORT) printf '443' ;;
        *) printf '' ;;
    esac
}

init_values() {
    local key
    VALUES=()
    if [[ -f "$ENV_FILE" ]]; then
        load_env_file
    fi
    LEGACY_TLS_MODE=""
    if [[ -f "$ENV_FILE" ]]; then
        LEGACY_TLS_MODE="$(sed -n 's/^SEALFORGE_TLS_MODE=//p' "$ENV_FILE" | head -n 1)"
    fi
    for key in "${ENV_KEYS[@]}"; do
        if [[ -z "${VALUES[$key]:-}" ]]; then
            VALUES["$key"]="$(default_value "$key")"
        fi
    done
}

setting_label() {
    case "$1" in
        POSTGRES_USER) printf 'PostgreSQL user' ;;
        POSTGRES_PASSWORD) printf 'PostgreSQL password' ;;
        WORKER_DB_PASSWORD) printf 'Worker DB role password' ;;
        APP_UID) printf 'Worker UID' ;;
        WORKER_MEM_LIMIT) printf 'Worker memory limit' ;;
        PKCS11_DIR) printf 'PKCS#11 module directory' ;;
        TRUST_DIR) printf 'CA trust directory' ;;
        SEALFORGE_PUBLIC_URL) printf 'Public URL' ;;
        SEALFORGE_TLS_CERT_FILE) printf 'Legacy TLS certificate (first start)' ;;
        SEALFORGE_TLS_KEY_FILE) printf 'Legacy TLS key (first start)' ;;
        SEALFORGE_MAX_UPLOAD_SIZE) printf 'Max upload size (MiB)' ;;
        SEALFORGE_IMAGE_VERSION) printf 'Docker Hub release tag' ;;
        SEALFORGE_WEB_IMAGE_DIGEST) printf 'Web image digest' ;;
        SEALFORGE_WORKER_IMAGE_DIGEST) printf 'Worker image digest' ;;
        SEALFORGE_NGINX_IMAGE_DIGEST) printf 'Nginx image digest' ;;
        SEALFORGE_HTTPS_PORT) printf 'HTTPS port' ;;
        *) printf '%s' "$1" ;;
    esac
}

setting_help() {
    case "$1" in
        POSTGRES_USER) printf 'PostgreSQL superuser name.' ;;
        POSTGRES_PASSWORD) printf 'PostgreSQL superuser password. Stored only in mode-600 .env.' ;;
        WORKER_DB_PASSWORD) printf 'Least-privilege worker role password; must match on Web and worker.' ;;
        APP_UID) printf 'Worker container UID for volume permissions. Default 1654; changing it after first start may need volume permission repair.' ;;
        WORKER_MEM_LIMIT) printf 'Worker memory limit, e.g. 256m or 1g. No swap.' ;;
        PKCS11_DIR) printf 'Host directory mounted read-only at /usr/lib/pkcs11.' ;;
        TRUST_DIR) printf 'Host CA directory imported into the worker trust store.' ;;
        SEALFORGE_PUBLIC_URL) printf 'HTTPS URL used for SAN validation and generated links.' ;;
        SEALFORGE_TLS_CERT_FILE) printf 'Import source for the very first start only; the managed store is authoritative afterwards.' ;;
        SEALFORGE_TLS_KEY_FILE) printf 'Import source for the very first start only; the managed store is authoritative afterwards.' ;;
        SEALFORGE_MAX_UPLOAD_SIZE) printf 'Upload limit in MiB (1-4096).' ;;
        SEALFORGE_IMAGE_VERSION) printf 'Signed release tag from the protected register.' ;;
        SEALFORGE_WEB_IMAGE_DIGEST) printf 'Web image index digest (64 lowercase hex).' ;;
        SEALFORGE_WORKER_IMAGE_DIGEST) printf 'Worker image index digest (64 lowercase hex).' ;;
        SEALFORGE_NGINX_IMAGE_DIGEST) printf 'Nginx image index digest (64 lowercase hex).' ;;
        SEALFORGE_HTTPS_PORT) printf 'Host port for HTTPS traffic. Default 443; must be 1-65535.' ;;
        *) printf '%s' "$1" ;;
    esac
}

is_secret_key() {
    [[ "$1" == "POSTGRES_PASSWORD" || "$1" == "WORKER_DB_PASSWORD" ]]
}

display_value() {
    local key="$1" value="${VALUES[$1]:-}"
    if is_secret_key "$key"; then
        [[ -n "$value" ]] && printf '********' || printf '(empty)'
    elif [[ "$key" == *"_DIGEST" && -n "$value" ]]; then
        printf '%s…' "${value:0:12}"
    elif [[ -z "$value" ]]; then
        printf '(empty)'
    else
        printf '%s' "$value"
    fi
}

validate_setting() {
    local key="$1" value="$2"
    [[ "$value" != *$'\n'* && "$value" != *$'\r'* && "$value" != *$'\t'* ]] \
        || { err "Control characters are not allowed."; return 1; }
    case "$key" in
        POSTGRES_USER)
            [[ "$value" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] || { err "Use letters, digits and underscore; start with a letter or underscore."; return 1; } ;;
        POSTGRES_PASSWORD|WORKER_DB_PASSWORD)
            [[ -n "$value" ]] || { err "Password cannot be empty."; return 1; }
            ((${#value} >= 12)) || warn "Password is shorter than 12 characters." ;;
        APP_UID)
            [[ "$value" =~ ^[1-9][0-9]*$ ]] || { err "UID must be a positive integer."; return 1; } ;;
        WORKER_MEM_LIMIT)
            [[ "$value" =~ ^[0-9]+[bkmg]?$ ]] || { err "Use a Docker memory value such as 256m or 1g."; return 1; } ;;
        PKCS11_DIR|TRUST_DIR)
            [[ -n "$value" ]] || { err "Path cannot be empty."; return 1; } ;;
        SEALFORGE_PUBLIC_URL)
            [[ "$value" =~ ^https://[^/[:space:]]+(/[^[:space:]]*)?$ ]] || { err "Use an https:// URL without spaces."; return 1; } ;;
        SEALFORGE_TLS_CERT_FILE|SEALFORGE_TLS_KEY_FILE)
            [[ "$value" =~ ^/etc/nginx/certs/[A-Za-z0-9._-]+$ ]] || { err "Use a file under /etc/nginx/certs/ (for example /etc/nginx/certs/fullchain.pem)."; return 1; } ;;
        SEALFORGE_MAX_UPLOAD_SIZE)
            [[ "$value" =~ ^[0-9]+$ ]] && (( value >= 1 && value <= 4096 )) || { err "Use an integer from 1 to 4096."; return 1; } ;;
        SEALFORGE_IMAGE_VERSION)
            [[ -n "$value" ]] || { err "Release tag is required for Docker Hub mode."; return 1; }
            if [[ -f "$SCRIPT_DIR/tests/ci/version-grammar.sh" ]]; then
                # shellcheck disable=SC1091
                . "$SCRIPT_DIR/tests/ci/version-grammar.sh"
                is_strict_semver "$value" || { err "Use a strict SemVer tag such as v1.2.3 or v1.2.3-beta.1."; return 1; }
            else
                [[ "$value" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { err "Use a strict SemVer tag such as v1.2.3."; return 1; }
            fi ;;
        SEALFORGE_WEB_IMAGE_DIGEST|SEALFORGE_WORKER_IMAGE_DIGEST|SEALFORGE_NGINX_IMAGE_DIGEST)
            [[ "$value" =~ ^[0-9a-f]{64}$ ]] || { err "Use the 64-character lowercase SHA-256 index digest."; return 1; } ;;
        SEALFORGE_HTTPS_PORT)
            [[ "$value" =~ ^[0-9]+$ ]] || { err "Port must be a decimal number."; return 1; }
            (( ${#value} > 6 )) && { err "Port value is too long."; return 1; }
            local port_num
            port_num=$(( 10#$value ))
            (( port_num >= 1 && port_num <= 65535 )) || { err "Port must be between 1 and 65535."; return 1; } ;;
    esac
    return 0
}

edit_setting() {
    local key="$1"
    local current="${VALUES[$key]:-}"
    local value=""
    if is_secret_key "$key"; then
        value=$(tui_password "$(setting_label "$key")" "$(setting_help "$key")

Leave empty to keep the current value.") || return 1
        [[ -n "$value" ]] || return 0
        if [[ "$key" == "POSTGRES_PASSWORD" || "$key" == "WORKER_DB_PASSWORD" ]]; then
            DB_SECRET_CHANGED=true
        fi
    else
        local shown="$current"
        [[ "$key" == *"_DIGEST" ]] && shown=""
        value=$(tui_input "$(setting_label "$key")" "$(setting_help "$key")" "$shown") || return 1
    fi
    validate_setting "$key" "$value" || return 1
    VALUES["$key"]="$value"
    if [[ "$key" == "POSTGRES_USER" && "$value" != "$current" ]]; then
        DB_SECRET_CHANGED=true
    fi
    return 0
}

review_text() {
    local key line
    local text="Deployment: $DEPLOY_DIR
Project:    $PROJECT_NAME
Source:     $SOURCE
USB:        $USB

Environment:
"
    for key in "${ENV_KEYS[@]}"; do
        printf -v line '  %-32s %s\n' "$key" "$(display_value "$key")"
        text+="$line"
    done
    text+="
Secrets are written only to $ENV_FILE (mode 600). They are never printed."
    printf '%s' "$text"
}

settings_menu() {
    DB_SECRET_CHANGED=false
    local choices=()
    local key choice
    while :; do
        choices=()
        for key in "${ENV_KEYS[@]}"; do
            choices+=("$key" "$(setting_label "$key"): $(display_value "$key")")
        done
        if [[ ! -f "$STATE_FILE" ]]; then
            choices+=("project" "Compose project name: $PROJECT_NAME")
        fi
        choices+=("source" "Image source: $SOURCE")
        choices+=("usb" "USB token overlay: $USB")
        choices+=("review" "Review and apply")

        choice=$(tui_menu "Settings" "All deployment inputs. Select a field to edit." "${choices[@]}") || return 1
        case "$choice" in
            review) return 0 ;;
            project)
                local project
                project=$(tui_input "Compose project" "Project name (lowercase)." "$PROJECT_NAME") || continue
                [[ "$project" =~ ^[a-z0-9][a-z0-9_-]{0,62}$ ]] || { tui_msg "Invalid project" "Use lowercase letters, digits, underscore or hyphen."; continue; }
                PROJECT_NAME="$project" ;;
            source)
                choose_source || continue ;;
            usb)
                if [[ "$USB" == "true" ]]; then USB=false; else USB=true; fi ;;
            *)
                edit_setting "$choice" || true ;;
        esac
    done
}

prompt_hub_inputs() {
    local version digest key
    while :; do
        version=$(tui_input "Docker Hub release" "Release tag from the protected register (for example v1.2.3)." "${VALUES[SEALFORGE_IMAGE_VERSION]}") || return 1
        validate_setting SEALFORGE_IMAGE_VERSION "$version" && break
    done
    VALUES[SEALFORGE_IMAGE_VERSION]="$version"
    for key in SEALFORGE_WEB_IMAGE_DIGEST SEALFORGE_WORKER_IMAGE_DIGEST SEALFORGE_NGINX_IMAGE_DIGEST; do
        while :; do
            digest=$(tui_input "$(setting_label "$key")" "$(setting_help "$key")

Copy this value from the protected release register, not from a download session." "${VALUES[$key]}") || return 1
            validate_setting "$key" "$digest" && break
        done
        VALUES["$key"]="$digest"
    done
}

choose_source() {
    local choice
    choice=$(tui_menu "Image source" "How should the SealForge images be provided?" \
        local "Build from this source tree (amd64 / arm64)" \
        hub "Pull digest-pinned images from Docker Hub") || return 1
    if [[ "$choice" == "hub" ]]; then
        if [[ "$ARCH" != "aarch64" && "$ARCH" != "arm64" ]]; then
            tui_msg "Docker Hub platform" "The current protected register contains linux/arm64 manifests only.

An amd64 deployment will fail its image preflight until an amd64 manifest is published and registered. You can continue to review the flow, or use the local build source."
        fi
        prompt_hub_inputs || return 1
    fi
    SOURCE="$choice"
    return 0
}

first_run_wizard() {
    choose_source || return 1

    local url
    url=$(tui_input "Public URL" "HTTPS URL users will open. The TLS certificate must match this host." "${VALUES[SEALFORGE_PUBLIC_URL]}") || return 1
    validate_setting SEALFORGE_PUBLIC_URL "$url" || return 1
    VALUES[SEALFORGE_PUBLIC_URL]="$url"

    TLS_IMPORT_CERT=""
    TLS_IMPORT_KEY=""
    local tls_choice
    tls_choice=$(tui_menu "TLS certificate" "HTTPS is mandatory. SealForge keeps one managed certificate in a persistent store." \
        provide "Supply a PEM certificate chain and private key now" \
        generate "Generate a self-signed certificate now (replace later from the TLS menu)") || return 1
    if [[ "$tls_choice" == "provide" ]]; then
        TLS_IMPORT_CERT=$(tui_input "TLS certificate" "Absolute path to the PEM certificate chain (leaf first)." "") || return 1
        TLS_IMPORT_KEY=$(tui_input "TLS private key" "Absolute path to the matching PEM private key." "") || return 1
        [[ -n "$TLS_IMPORT_CERT" && -n "$TLS_IMPORT_KEY" ]] || {
            tui_msg "TLS certificate" "Both the certificate chain and the private key are required. A failed import does not fall back to a generated certificate."
            return 1
        }
        tls_validate_supplied || return 1
    fi

    local db_user
    db_user=$(tui_input "PostgreSQL user" "Superuser name." "${VALUES[POSTGRES_USER]}") || return 1
    validate_setting POSTGRES_USER "$db_user" || return 1
    VALUES[POSTGRES_USER]="$db_user"

    if ! tui_yesno "Database passwords" "Keep the generated/current strong passwords for PostgreSQL and the worker role?

Choose No to enter them yourself."; then
        local password
        password=$(tui_password "PostgreSQL password" "Enter the PostgreSQL password.") || return 1
        validate_setting POSTGRES_PASSWORD "$password" || return 1
        VALUES[POSTGRES_PASSWORD]="$password"
        password=$(tui_password "Worker DB password" "Enter the worker role password.") || return 1
        validate_setting WORKER_DB_PASSWORD "$password" || return 1
        VALUES[WORKER_DB_PASSWORD]="$password"
    fi

    if tui_yesno "USB token" "Enable the physical USB token overlay (pcscd sidecar)?"; then
        USB=true
    else
        USB=false
    fi

    if tui_yesno "Advanced settings" "Review all deployment environment variables before installing?"; then
        settings_menu || return 1
    fi

    tui_text "Review" "$(review_text)"
    tui_yesno "Confirm deployment" "Proceed with install using these settings?" || return 1
    return 0
}

# --- deployment files --------------------------------------------------

copy_tree() {
    local source="$1" target="$2"
    mkdir -p "$target"
    tar -C "$source" \
        --exclude='./.git' \
        --exclude='./.env' \
        --exclude='./certs' \
        --exclude='./pkcs11' \
        --exclude='./trust' \
        --exclude='*/bin' \
        --exclude='*/obj' \
        -cf - . | tar -C "$target" -xf - \
        || die "Could not copy deployment files from $source to $target."
}

fix_deploy_ownership() {
    if [[ "$DRY_RUN" == "true" ]]; then
        return 0
    fi
    chown -R root:root "$DEPLOY_DIR"
    chmod -R go-w "$DEPLOY_DIR"
    chmod 0750 "$DEPLOY_DIR"
    chmod 0755 "$DEPLOY_DIR/certs" "$DEPLOY_DIR/pkcs11" "$DEPLOY_DIR/trust" 2>/dev/null || true
    if [[ -f "$ENV_FILE" ]]; then chmod 600 "$ENV_FILE"; fi
    if [[ -f "$DEPLOY_DIR/certs/key.pem" ]]; then chmod 600 "$DEPLOY_DIR/certs/key.pem"; fi
}

assert_separate_dirs() {
    SOURCE_REAL="$(realpath -e "$SCRIPT_DIR" 2>/dev/null || true)"
    DEPLOY_REAL="$(realpath -m "$DEPLOY_DIR" 2>/dev/null || true)"
    [[ -n "$SOURCE_REAL" ]] || die "Cannot resolve the source checkout: $SCRIPT_DIR"
    [[ -n "$DEPLOY_REAL" && "$DEPLOY_REAL" != "/" ]] || die "Invalid deployment directory: $DEPLOY_DIR"
    [[ "$DEPLOY_REAL" != "$SOURCE_REAL" ]] \
        || die "The deployment directory must differ from the source checkout. Choose --dir /opt/sealforge."
    [[ "$DEPLOY_REAL" != "$SOURCE_REAL"/* ]] \
        || die "The deployment directory must be outside the source checkout: $DEPLOY_DIR"
    [[ "$SOURCE_REAL" != "$DEPLOY_REAL"/* ]] \
        || die "The deployment directory must not contain the source checkout: $DEPLOY_DIR"
}

assert_deploy_trust() {
    [[ "$DRY_RUN" != "true" ]] || return 0
    ((EUID == 0)) || return 0
    [[ -d "$DEPLOY_DIR" ]] || return 0
    local path owner group mode
    for path in "$DEPLOY_DIR" "$DEPLOY_DIR/docker-compose.yml" \
        "$DEPLOY_DIR/docker-compose.prod.yml" "$DEPLOY_DIR/docker-compose.usb.yml" \
        "$DEPLOY_DIR/.env" "$DEPLOY_DIR/$STATE_FILE_NAME"; do
        [[ -e "$path" ]] || continue
        owner="$(stat -c '%u' "$path" 2>/dev/null || true)"
        group="$(stat -c '%g' "$path" 2>/dev/null || true)"
        mode="$(stat -c '%a' "$path" 2>/dev/null || true)"
        [[ "$owner" == "0" && "$group" == "0" ]] \
            || die "Refusing to use a deployment path not owned by root: $path
Run: chown -R root:root $DEPLOY_DIR"
        [[ "$mode" =~ ^[0-7]+$ ]] && (((8#$mode & 0022) == 0)) \
            || die "Refusing to use a deployment path writable by group or other: $path
Run: chmod -R go-w $DEPLOY_DIR"
    done
}

prepare_deploy_dir() {
    info "Preparing deployment directory: $DEPLOY_DIR"
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would prepare $DEPLOY_DIR from $SCRIPT_DIR"
        return 0
    fi

    if [[ -f "$DEPLOY_DIR/docker-compose.yml" ]]; then
        ok "Existing deployment files found; keeping them."
    else
        assert_separate_dirs
        if [[ -d "$DEPLOY_DIR" ]]; then
            local entry base unexpected=()
            shopt -s nullglob dotglob
            for entry in "$DEPLOY_DIR"/*; do
                base="${entry##*/}"
                case "$base" in
                    certs|pkcs11|trust|.env|.env.example) ;;
                    *) unexpected+=("$base") ;;
                esac
            done
            shopt -u nullglob dotglob
            ((${#unexpected[@]} == 0)) \
                || die "Deployment directory contains unexpected entries: ${unexpected[*]}
Choose an empty directory with --dir or clean it manually: $DEPLOY_DIR"
        fi
        copy_tree "$SCRIPT_DIR" "$DEPLOY_DIR"
        ok "Deployment files copied."
    fi
    mkdir -p "$DEPLOY_DIR/certs" "$DEPLOY_DIR/pkcs11" "$DEPLOY_DIR/trust"
    fix_deploy_ownership
}

sync_deploy_files() {
    [[ -f "$SCRIPT_DIR/docker-compose.yml" ]] \
        || die "Source checkout is missing docker-compose.yml; cannot sync deployment files."
    assert_deploy_trust
    if [[ "$(realpath -e "$SCRIPT_DIR" 2>/dev/null || true)" == "$(realpath -m "$DEPLOY_DIR" 2>/dev/null || true)" ]]; then
        info "Already running from the deployment directory; nothing to sync."
        return 0
    fi
    assert_separate_dirs
    tui_yesno "Sync deployment files" "Copy the current Compose files, Dockerfiles and source from:

$SCRIPT_DIR

to:

$DEPLOY_DIR

.env, certs/, pkcs11/ and trust/ are never touched. Existing files are
overwritten; removed files are not deleted." || return 0
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would sync deployment files into $DEPLOY_DIR"
        return 0
    fi
    copy_tree "$SCRIPT_DIR" "$DEPLOY_DIR"
    fix_deploy_ownership
    ok "Deployment files synchronized."
}

format_env_value() {
    local value="$1"
    [[ "$value" != *"'"* ]] || { err "Single quotes are not supported in values."; return 1; }
    if [[ -z "$value" ]]; then
        printf ''
    elif [[ "$value" =~ ^[A-Za-z0-9_./:@%+=,-]*$ ]]; then
        printf '%s' "$value"
    else
        printf "'%s'" "$value"
    fi
}

write_env_file() {
    info "Writing environment file: $ENV_FILE"
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would write environment values to $ENV_FILE (mode 600)."
        return 0
    fi
    local old_umask
    old_umask="$(umask)"
    umask 077
    local tmp
    tmp="$(mktemp "$ENV_FILE.tmp.XXXXXX")" || die "Could not create a temporary environment file."
    local key value
    {
        printf '# Managed by sealforge-tui.sh. Keep this file mode 600.\n'
        printf '# INTERNAL_API_SECRET and the SecretProtector key are auto-provisioned.\n\n'
        for key in "${ENV_KEYS[@]}"; do
            value="${VALUES[$key]:-}"
            if [[ -z "$value" && ( "$key" == SEALFORGE_*_DIGEST || "$key" == SEALFORGE_IMAGE_VERSION ) ]]; then
                continue
            fi
            printf '%s=%s\n' "$key" "$(format_env_value "$value")"
        done
    } >"$tmp"
    chmod 600 "$tmp"
    mv -f "$tmp" "$ENV_FILE"
    chmod 600 "$ENV_FILE"
    umask "$old_umask"
}

compose_args() {
    local -a files=(-f "$DEPLOY_DIR/docker-compose.yml")
    if [[ "$SOURCE" == "hub" ]]; then
        files+=(-f "$DEPLOY_DIR/docker-compose.prod.yml")
    fi
    if [[ "$USB" == "true" ]]; then
        files+=(-f "$DEPLOY_DIR/docker-compose.usb.yml")
    fi
    printf '%s\n' "${files[@]}"
}

compose() {
    local -a args=()
    local -a scrub=()
    local line key
    while IFS= read -r line; do
        args+=("$line")
    done < <(compose_args)
    for key in "${ENV_KEYS[@]}" COMPOSE_FILE COMPOSE_PROJECT_NAME COMPOSE_PROFILES COMPOSE_ENV_FILES; do
        scrub+=(-u "$key")
    done
    env "${scrub[@]}" docker compose --project-directory "$DEPLOY_DIR" -p "$PROJECT_NAME" "${args[@]}" "$@"
}

run() {
    if [[ "$DRY_RUN" == "true" ]]; then
        printf '%s[DRY-RUN]%s' "$C_DIM" "$C_RESET"
        printf ' %q' "$@"
        printf '\n'
        return 0
    fi
    "$@"
}

verify_hub_images() {
    local script="$DEPLOY_DIR/deploy/scripts/verify-production-images.sh"
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would run the production image preflight with the selected tag and digests."
        return 0
    fi
    [[ -f "$script" ]] || die "Production image preflight script not found: $script"
    info "Verifying the Docker Hub tag/digest contract ..."
    if ! (
        export SEALFORGE_IMAGE_VERSION="${VALUES[SEALFORGE_IMAGE_VERSION]}"
        export SEALFORGE_WEB_IMAGE_DIGEST="${VALUES[SEALFORGE_WEB_IMAGE_DIGEST]}"
        export SEALFORGE_WORKER_IMAGE_DIGEST="${VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]}"
        export SEALFORGE_NGINX_IMAGE_DIGEST="${VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]}"
        cd "$DEPLOY_DIR"
        bash "$script"
    ); then
        warn "Docker Hub image preflight failed. Check the release tag/digests, docker login and arm64 host, or use the local build source."
        return 1
    fi
}

# --- TLS certificate store ---------------------------------------------
# The managed store inside the nginx volume is authoritative. The TUI runs the
# same helper that the nginx image uses; it never needs a Docker socket.

tls_helper_path() {
    local helper="$DEPLOY_DIR/deploy/nginx/sealforge-tls.sh"
    [[ -f "$helper" ]] || helper="$SCRIPT_DIR/deploy/nginx/sealforge-tls.sh"
    printf '%s' "$helper"
}

# Validates a supplied pair without activating it. The same helper that runs in
# the nginx image performs every check, so the TUI cannot accept a pair the
# proxy would later reject.
tls_validate_supplied() {
    local helper
    helper="$(tls_helper_path)"
    [[ -f "$helper" ]] || { err "TLS helper is missing: $helper"; return 1; }
    [[ -f "$TLS_IMPORT_CERT" && -r "$TLS_IMPORT_CERT" ]] \
        || { err "TLS certificate is not readable: $TLS_IMPORT_CERT"; return 1; }
    [[ -f "$TLS_IMPORT_KEY" && -r "$TLS_IMPORT_KEY" ]] \
        || { err "TLS private key is not readable: $TLS_IMPORT_KEY"; return 1; }

    local staging
    staging="$(mktemp -d "${TMPDIR:-/tmp}/sealforge-tls-import.XXXXXX")"
    if ! SEALFORGE_CERT_DIR="$staging" SEALFORGE_PUBLIC_URL="${VALUES[SEALFORGE_PUBLIC_URL]}" \
        sh "$helper" import --cert "$TLS_IMPORT_CERT" --key "$TLS_IMPORT_KEY" >/dev/null; then
        rm -rf "$staging"
        tui_msg "TLS certificate rejected" "SealForge did not accept the supplied certificate and key.

The terminal log shows the exact validation failure. Fix the files and rerun the install; a failed import is never treated as 'skip'."
        return 1
    fi
    rm -rf "$staging"
}

install_tls_inputs() {
    [[ -n "${TLS_IMPORT_CERT:-}" ]] || return 0
    tls_validate_supplied || return 1

    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would place the validated certificate in $DEPLOY_DIR/certs for the first start."
        return 0
    fi
    mkdir -p "$DEPLOY_DIR/certs"
    if [[ "$(realpath -m "$TLS_IMPORT_CERT")" != "$(realpath -m "$DEPLOY_DIR/certs/fullchain.pem")" ]]; then
        cp -f "$TLS_IMPORT_CERT" "$DEPLOY_DIR/certs/fullchain.pem"
    fi
    if [[ "$(realpath -m "$TLS_IMPORT_KEY")" != "$(realpath -m "$DEPLOY_DIR/certs/key.pem")" ]]; then
        cp -f "$TLS_IMPORT_KEY" "$DEPLOY_DIR/certs/key.pem"
    fi
    chmod 644 "$DEPLOY_DIR/certs/fullchain.pem"
    chmod 600 "$DEPLOY_DIR/certs/key.pem"
    ok "TLS certificate staged for the first start."
}

tls_store_import() {
    local cert="$1" key="$2"
    [[ -f "$cert" && -f "$key" ]] || return 1
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would import $cert and $key into the managed TLS store."
        return 0
    fi
    compose run --rm --no-deps --entrypoint /usr/local/bin/sealforge-tls.sh \
        -v "$cert:/run/tls-input/cert.pem:ro" \
        -v "$key:/run/tls-input/key.pem:ro" \
        nginx import --cert /run/tls-input/cert.pem --key /run/tls-input/key.pem
}

# One-time migration of the removed SEALFORGE_TLS_MODE setting. Only a real
# "external" deployment needs an import; a former "local-self-signed" store
# already holds the active pair, so its fingerprint stays unchanged.
migrate_legacy_tls() {
    local mode
    mode="${LEGACY_TLS_MODE:-}"
    if [[ -z "$mode" && -f "$ENV_FILE" ]]; then
        mode="$(sed -n 's/^SEALFORGE_TLS_MODE=//p' "$ENV_FILE" | head -n 1)"
    fi
    [[ -n "$mode" ]] || return 0
    info "Migrating the legacy TLS mode setting (one time) ..."
    if [[ "$DRY_RUN" == "true" ]]; then
        if [[ "$mode" == "external" ]]; then
            dim "[DRY-RUN] Would import a legacy external certificate into the managed store and stop writing SEALFORGE_TLS_MODE."
        else
            dim "[DRY-RUN] Would keep the existing store certificate and stop writing the removed SEALFORGE_TLS_MODE."
        fi
        return 0
    fi
    if [[ "$mode" == "external" ]]; then
        local cert key
        cert="${VALUES[SEALFORGE_TLS_CERT_FILE]:-}"
        key="${VALUES[SEALFORGE_TLS_KEY_FILE]:-}"
        cert="${cert:-/etc/nginx/certs/fullchain.pem}"
        key="${key:-/etc/nginx/certs/key.pem}"
        local host_cert="$DEPLOY_DIR/certs/$(basename "$cert")"
        local host_key="$DEPLOY_DIR/certs/$(basename "$key")"
        [[ -f "$host_cert" ]] || host_cert="$DEPLOY_DIR/certs/sealforge.crt"
        [[ -f "$host_key" ]] || host_key="$DEPLOY_DIR/certs/sealforge.key"
        if [[ ! -f "$host_cert" || ! -f "$host_key" ]]; then
            err "Legacy TLS mode was external, but $DEPLOY_DIR/certs does not contain the certificate pair."
            err "Place the certificate and key there, or use the TLS certificate menu after installing."
            return 1
        fi
        if ! tls_store_import "$host_cert" "$host_key"; then
            err "Legacy certificate import failed. No deployment change was made."
            return 1
        fi
        ok "Legacy TLS certificate imported into the managed store."
    fi
    LEGACY_TLS_MODE=""
}

tls_store() {
    if [[ "$DRY_RUN" == "true" ]]; then
        printf '[DRY-RUN] tls helper:'
        printf ' %q' "$@"
        printf '\n'
        return 0
    fi
    compose run --rm --no-deps --entrypoint /usr/local/bin/sealforge-tls.sh nginx "$@"
}

tls_presented_fingerprint() {
    local port="$1" host="$2"
    if [[ "$host" =~ ^[0-9.]+$ || "$host" == *:* ]]; then
        openssl s_client -connect "127.0.0.1:${port}" </dev/null 2>/dev/null \
            | openssl x509 -noout -fingerprint -sha256 2>/dev/null \
            | sed 's/^.*=//' | tr -d ':' | tr '[:lower:]' '[:upper:]'
    else
        openssl s_client -connect "127.0.0.1:${port}" -servername "$host" </dev/null 2>/dev/null \
            | openssl x509 -noout -fingerprint -sha256 2>/dev/null \
            | sed 's/^.*=//' | tr -d ':' | tr '[:lower:]' '[:upper:]'
    fi
}

tls_wait_and_verify() {
    local expected port host attempt presented
    expected="$(printf '%s' "$1" | tr -d ':' | tr '[:lower:]' '[:upper:]')"
    port="$2"
    host="$3"
    printf 'Waiting for HTTPS with the expected certificate'
    for attempt in $(seq 1 30); do
        presented="$(tls_presented_fingerprint "$port" "$host" || true)"
        if [[ -n "$presented" && "$presented" == "$expected" ]]; then
            printf ' OK\n'
            # Identity is proven by the fingerprint above; curl only checks that
            # the application answers, so -k here is not the acceptance proof.
            if curl -kfsS --max-time 5 -H "Host: $host" "https://127.0.0.1:${port}/health" >/dev/null 2>&1; then
                return 0
            fi
            warn "The certificate matches but the health endpoint did not answer."
            return 1
        fi
        printf '.'
        sleep 2
    done
    printf ' FAILED\n'
    warn "The served certificate fingerprint does not match the activated certificate."
    return 1
}

tls_apply_and_verify() {
    local expected="$1" port host
    port="${VALUES[SEALFORGE_HTTPS_PORT]:-443}"
    host="$(public_host)"
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would stop nginx, restart sealforge-web, start nginx and verify the TLS fingerprint."
        return 0
    fi
    compose stop nginx || { warn "Could not stop nginx."; return 1; }
    compose restart sealforge-web || { warn "Could not restart sealforge-web."; return 1; }
    compose start nginx || { warn "Could not start nginx with the new certificate."; return 1; }
    tls_wait_and_verify "$expected" "$port" "$host"
}

tls_apply_with_rollback() {
    local expected="$1" previous
    if tls_apply_and_verify "$expected"; then
        ok "TLS certificate active and verified."
        return 0
    fi
    warn "TLS activation did not pass verification. Restoring the previous certificate."
    if tls_store rollback; then
        previous="$(tls_store fingerprint || true)"
        if [[ -n "$previous" ]] && tls_apply_and_verify "$previous"; then
            warn "Previous certificate restored and verified."
            return 1
        fi
    fi
    err "The previous certificate could not be restored automatically. Inspect the deployment before signing resumes."
    return 1
}

public_host() {
    local url="${VALUES[SEALFORGE_PUBLIC_URL]:-https://localhost}"
    url="${url#https://}"
    url="${url%%/*}"
    url="${url%%:*}"
    printf '%s' "$url"
}

wait_health() {
    local port="${VALUES[SEALFORGE_HTTPS_PORT]:-443}"
    local url="https://127.0.0.1:${port}/health"
    local host
    host="$(public_host)"
    local attempt
    printf 'Waiting for health endpoint'
    for attempt in $(seq 1 60); do
        if curl -kfsS --max-time 3 -H "Host: $host" "$url" >/dev/null 2>&1; then
            printf ' OK\n'
            return 0
        fi
        printf '.'
        sleep 2
    done
    printf ' FAILED\n'
    return 1
}

deploy_stack() {
    if [[ "$SOURCE" == "hub" ]]; then
        local hub_key
        for hub_key in SEALFORGE_IMAGE_VERSION SEALFORGE_WEB_IMAGE_DIGEST \
            SEALFORGE_WORKER_IMAGE_DIGEST SEALFORGE_NGINX_IMAGE_DIGEST; do
            validate_setting "$hub_key" "${VALUES[$hub_key]:-}" || {
                tui_msg "Docker Hub inputs" "Docker Hub mode requires the release tag and all three 64-character image digests from the protected register.

Edit them under Update environment settings, or switch to the local build source."
                return 1
            }
        done
    fi
    info "Validating the merged Compose model ..."
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would run docker compose config --quiet."
    elif ! compose config --quiet; then
        warn "Compose validation failed. Fix the settings and retry."
        return 1
    fi

    if [[ "$SOURCE" == "hub" ]]; then
        verify_hub_images || return 1
        if ! run compose pull; then
            warn "Image pull failed. Check Docker Hub access and credentials."
            return 1
        fi
    else
        if ! run compose build --pull; then
            warn "Image build failed. Fix the build error and retry."
            return 1
        fi
    fi

    # Runs with the freshly prepared nginx image, which carries the store helper.
    if ! migrate_legacy_tls; then
        warn "Legacy TLS certificate migration failed. The stack was not started."
        return 1
    fi

    info "Starting the stack ..."
    if ! run compose up -d --remove-orphans; then
        warn "Compose startup failed. Inspect the service logs from the main menu."
        return 1
    fi

    if [[ "$DRY_RUN" == "true" ]]; then
        ok "Dry run complete. No host changes were made."
        return 0
    fi

    if wait_health; then
        ok "SealForge is healthy."
    else
        warn "Health check did not pass. Recent service status:"
        compose ps || true
        warn "Inspect logs from the main menu. The deployment was kept for troubleshooting."
        return 1
    fi
}

install_hotplug() {
    local script="$DEPLOY_DIR/deploy/scripts/sealforge-hotplug-install.sh"
    if [[ "$USB" != "true" ]]; then
        if [[ "$HOTPLUG_INSTALLED" == "true" && -f "$script" ]]; then
            if tui_yesno "USB hotplug" "The USB overlay is disabled but the hotplug chain installed by this TUI is still present. Remove it?"; then
                run bash "$script" uninstall || warn "Hotplug removal failed."
                HOTPLUG_INSTALLED=false
            fi
        fi
        return 0
    fi
    if [[ "$PROJECT_NAME" != "sealforge" ]]; then
        warn "USB hotplug rescan only supports the default Compose project 'sealforge'; the stack runs without it. Restart the pcscd sidecar manually after replugging the token."
        return 0
    fi
    if ! command -v systemctl >/dev/null 2>&1; then
        warn "USB hotplug helper needs systemd/udev; skipping its installation."
        return 0
    fi
    [[ -f "$script" ]] || { warn "Hotplug installer not found: $script"; return 0; }
    info "Installing the USB hotplug chain ..."
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would run $script install"
        return 0
    fi
    if bash "$script" install; then
        HOTPLUG_INSTALLED=true
        return 0
    fi
    warn "USB hotplug installation failed. The stack is running; fix the helper and redeploy from Update environment settings."
    return 0
}

first_run_summary() {
    local text="Installation complete.

URL:          ${VALUES[SEALFORGE_PUBLIC_URL]}
Project:      $PROJECT_NAME
Directory:    $DEPLOY_DIR
Source:       $SOURCE
USB overlay:  $USB

First sign-in:
  1. If no administrator was created, choose Set up first administrator.
  2. Open ${VALUES[SEALFORGE_PUBLIC_URL]} on a trusted network.
  3. Sign in to enroll MFA and save the recovery codes, then sign in again.
  4. Enroll the token under Admin → Tokens and grant a Signing Permission.
  5. Open TLS certificate in this menu to confirm the active certificate.
     A freshly generated self-signed certificate is not trusted by clients
     until you import a CA-issued certificate and trust its CA root.

Use System backup / restore to keep an encrypted copy of this installation."
    tui_text "Installed" "$text"
}

# --- commands ----------------------------------------------------------

cmd_install() {
    local fresh_install=false
    preflight
    assert_deploy_trust

    if [[ -f "$STATE_FILE" ]]; then
        if ! tui_yesno "Existing deployment" "A TUI deployment already exists at $DEPLOY_DIR.

Reconfigure and redeploy it with the current settings?"; then
            return 0
        fi
        init_values
        settings_menu || return 0
        prepare_deploy_dir
        if [[ "$DB_SECRET_CHANGED" == "true" ]]; then
            tui_msg "Database credentials changed" "Changing the PostgreSQL user or passwords in .env does not change an existing PostgreSQL role or database.

Apply the change to PostgreSQL separately, or keep the original credentials.
The worker role password is reconciled by the Web service on startup."
        fi
    else
        fresh_install=true
        init_values
        first_run_wizard || return 0
        check_project_collision || return 0
        prepare_deploy_dir
        install_tls_inputs || return 0
    fi

    write_env_file
    save_state
    if deploy_stack; then
        install_hotplug
        save_state
        if [[ "$fresh_install" == "true" ]]; then
            cmd_setup_admin
        fi
        first_run_summary
    fi
}

cmd_settings() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    assert_deploy_trust
    preflight
    init_values
    settings_menu || return 0
    if [[ "$DB_SECRET_CHANGED" == "true" ]]; then
        tui_msg "Database credentials changed" "Changing the PostgreSQL user or passwords in .env does not change an existing PostgreSQL role or database.

Apply the change to PostgreSQL separately, or keep the original credentials."
    fi
    tui_text "Review" "$(review_text)"
    tui_yesno "Apply settings" "Write the settings and redeploy now?" || return 0
    write_env_file
    save_state
    if deploy_stack; then
        install_hotplug
        save_state
    fi
}

cmd_status() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    init_values
    local text="Project: $PROJECT_NAME
Directory: $DEPLOY_DIR
Source: $SOURCE
USB: $USB

"
    text+="$(compose ps 2>&1 || true)"
    local port="${VALUES[SEALFORGE_HTTPS_PORT]:-443}"
    if curl -kfsS --max-time 5 -H "Host: $(public_host)" "https://127.0.0.1:${port}/health" >/dev/null 2>&1; then
        text+=$'\n\nHealth: OK'
    else
        text+=$'\n\nHealth: NOT REPORTED'
    fi
    tui_text "Status" "$text"
}

cmd_logs() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    local choice
    choice=$(tui_menu "Logs" "Select a service to tail (last 120 lines)." \
        all "All services" \
        sealforge-web "Web / API" \
        sealforge-worker-jsign "Signing worker" \
        nginx "Nginx" \
        postgres "PostgreSQL" \
        sealforge-pcscd "pcscd sidecar") || return 0
    local output
    if [[ "$choice" == "all" ]]; then
        output="$(compose logs --tail 120 2>&1 || true)"
    else
        output="$(compose logs --tail 120 "$choice" 2>&1 || true)"
    fi
    tui_text "Logs — $choice" "$output"
}

cmd_restart_proxy() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    tui_yesno "Restart proxy and web" "Restart nginx and sealforge-web?

Use this after replacing TLS certificates. The worker is not restarted." || return 0
    if run compose restart nginx sealforge-web; then
        ok "nginx and sealforge-web restarted."
    else
        die "Restart failed."
    fi
}

# --- TLS certificate menu ----------------------------------------------

cmd_tls_status() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    init_values
    local status
    if ! status="$(tls_store status)"; then
        tui_msg "TLS certificate" "The TLS store could not be read. Check that the nginx image is available and inspect the terminal log."
        return 1
    fi
    tui_text "TLS certificate" "$status"
}

cmd_tls_import() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    init_values
    local cert key out expected
    cert=$(tui_input "TLS certificate" "Absolute path to the PEM certificate chain (leaf first)." "") || return 0
    key=$(tui_input "TLS private key" "Absolute path to the matching PEM private key." "") || return 0
    [[ -n "$cert" && -n "$key" ]] || return 0
    [[ -f "$cert" && -r "$cert" ]] || { tui_msg "TLS certificate" "Cannot read $cert"; return 0; }
    [[ -f "$key" && -r "$key" ]] || { tui_msg "TLS private key" "Cannot read $key"; return 0; }
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would import $cert and $key, restart nginx/web and verify the fingerprint."
        return 0
    fi
    if ! out="$(compose run --rm --no-deps --entrypoint /usr/local/bin/sealforge-tls.sh \
        -v "$cert:/run/tls-input/cert.pem:ro" \
        -v "$key:/run/tls-input/key.pem:ro" \
        nginx import --cert /run/tls-input/cert.pem --key /run/tls-input/key.pem 2>&1)"; then
        tui_msg "TLS certificate rejected" "The certificate and key were not accepted. Nothing was changed.

$out"
        return 1
    fi
    expected="$(tls_store fingerprint)" || return 1
    tls_apply_with_rollback "$expected" || return 1
    tui_msg "TLS certificate updated" "The new certificate is active and the HTTPS fingerprint was verified.

SHA-256: $expected

Install the issuing CA root on every client (browsers, API consumers, CI runners). SealForge cannot verify client trust."
}

cmd_tls_csr() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    init_values
    local csr path="$DEPLOY_DIR/certs/request.csr"
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would generate a pending key and CSR for $(public_host)."
        return 0
    fi
    if ! csr="$(tls_store csr)"; then
        tui_msg "CSR generation failed" "The pending key and CSR could not be created. Inspect the terminal log."
        return 1
    fi
    mkdir -p "$DEPLOY_DIR/certs"
    printf '%s\n' "$csr" >"$path"
    chmod 644 "$path"
    tui_text "Certificate signing request" "Send this CSR to your CA, then use 'Install signed certificate' with the returned chain.

Written to: $path

$csr"
}

cmd_tls_install_response() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    init_values
    local cert ca out expected
    cert=$(tui_input "Signed certificate" "Absolute path to the CA-signed PEM chain for the pending CSR (leaf first)." "") || return 0
    [[ -n "$cert" ]] || return 0
    ca=$(tui_input "Issuing CA (optional)" "Absolute path to the issuing CA root for an extra verify step. Leave empty to skip." "") || return 0
    [[ -f "$cert" && -r "$cert" ]] || { tui_msg "Signed certificate" "Cannot read $cert"; return 0; }
    if [[ -n "$ca" && ( ! -f "$ca" || ! -r "$ca" ) ]]; then
        tui_msg "Issuing CA" "Cannot read $ca"
        return 0
    fi
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would install $cert for the pending CSR, restart nginx/web and verify the fingerprint."
        return 0
    fi
    local -a args=(--cert /run/tls-input/cert.pem)
    local -a mounts=(-v "$cert:/run/tls-input/cert.pem:ro")
    if [[ -n "$ca" ]]; then
        args+=(--ca /run/tls-input/ca.pem)
        mounts+=(-v "$ca:/run/tls-input/ca.pem:ro")
    fi
    if ! out="$(compose run --rm --no-deps --entrypoint /usr/local/bin/sealforge-tls.sh \
        "${mounts[@]}" nginx install-response "${args[@]}" 2>&1)"; then
        tui_msg "Signed certificate rejected" "The response was not accepted and the pending CSR is unchanged.

$out"
        return 1
    fi
    expected="$(tls_store fingerprint)" || return 1
    tls_apply_with_rollback "$expected" || return 1
    tui_msg "TLS certificate updated" "The signed certificate is active and the HTTPS fingerprint was verified.

SHA-256: $expected"
}

cmd_tls_menu() {
    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    local choice
    choice=$(tui_menu "TLS certificate" "One managed certificate store. HTTPS is always enabled; client trust is the operator's responsibility." \
        status "Show the active certificate and pending CSR" \
        import "Upload a PEM certificate chain and private key" \
        csr "Generate a CSR for a new private key" \
        install "Install a signed certificate for the pending CSR" \
        restart "Restart nginx + web without changing the certificate") || return 0
    case "$choice" in
        status) cmd_tls_status ;;
        import) cmd_tls_import ;;
        csr) cmd_tls_csr ;;
        install) cmd_tls_install_response ;;
        restart) cmd_restart_proxy ;;
    esac
}

cmd_restore_system_backup() {
    local archive target
    local -a replacement=()
    archive=$(tui_input "Restore system backup" "Enter the absolute path to the encrypted backup.") || return 0
    [[ -n "$archive" ]] || return 0
    target="$DEPLOY_DIR"
    if [[ -f "$STATE_FILE" ]]; then
        replacement=(--replace "$DEPLOY_DIR")
        target=$(tui_input "Restore destination" \
            "Select a new, empty directory. The current deployment will stop but its files and volumes will be kept." \
            "$DEPLOY_DIR-restored-$(date -u +%Y%m%dT%H%M%SZ)") || return 0
    fi
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would verify the encrypted backup and restore to $target."
        return 0
    fi
    if [[ ! -f "$STATE_FILE" ]]; then
        preflight
    fi
    if python3 -I "$BACKUP_HELPER" restore "$archive" --directory "$target" "${replacement[@]}"; then
        DEPLOY_DIR="$target"
        ENV_FILE="$DEPLOY_DIR/$ENV_FILE_NAME"
        STATE_FILE="$DEPLOY_DIR/$STATE_FILE_NAME"
        load_state
        if [[ "$USB" == "true" ]]; then
            warn "Reconnect the token and check the host's PC/SC hotplug setup for project $PROJECT_NAME."
        fi
        ok "Use --dir $DEPLOY_DIR to manage the restored installation."
    fi
    return 0
}

cmd_system_backup() {
    local choice archive
    choice=$(tui_menu "System backup / restore" "Backups contain deployment credentials. Store the encrypted file and passphrase separately." \
        create "Create encrypted backup" verify "Verify backup" restore "Restore to a new deployment") || return 0
    case "$choice" in
        create)
            archive=$(tui_input "Create system backup" "Enter an absolute output path outside the installation." \
                "$DEPLOY_DIR-$(date -u +%Y%m%dT%H%M%SZ).tar.age") || return 0
            tui_yesno "Pause the deployment" "This stops Web, nginx and the signing worker while capturing the backup.
Let signing work finish first. The worker may need the PIN again after it starts.
The backup includes the PKCS#11 files you supplied. Proceed only if you may copy them." || return 0
            run python3 -I "$BACKUP_HELPER" create "$archive" --directory "$DEPLOY_DIR" || return 0
            ;;
        verify)
            archive=$(tui_input "Verify system backup" "Enter the absolute path to the encrypted backup.") || return 0
            [[ -n "$archive" ]] || return 0
            run python3 -I "$BACKUP_HELPER" verify "$archive" || return 0
            ;;
        restore) cmd_restore_system_backup ;;
    esac
}

project_volumes() {
    docker volume ls -q --filter "label=com.docker.compose.project=$PROJECT_NAME" 2>/dev/null || true
}

remove_volumes() {
    local mode="$1"
    local volume label
    for volume in $(project_volumes); do
        label="$(docker volume inspect "$volume" --format '{{index .Labels "com.docker.compose.volume"}}' 2>/dev/null || true)"
        if [[ "$mode" == "all" || ( "$mode" == "db" && "$label" == "pgdata" ) ]]; then
            if run docker volume rm "$volume"; then
                ok "Removed volume: $volume"
            else
                warn "Could not remove volume: $volume"
            fi
        else
            dim "Kept volume: $volume ($label)"
        fi
    done
}

cmd_uninstall() {
    init_values
    if [[ ! -f "$STATE_FILE" && ! -f "$DEPLOY_DIR/docker-compose.yml" ]]; then
        tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."
        return 0
    fi
    assert_deploy_trust
    if [[ "$DRY_RUN" != "true" ]]; then
        docker info >/dev/null 2>&1 || die "Docker Engine is not running; refusing to report a partial uninstall."
    fi
    tui_yesno "Uninstall" "Stop and remove the SealForge containers for project '$PROJECT_NAME'?

Use System backup / restore first if you need to keep an encrypted copy." || return 0

    local data_choice
    data_choice=$(tui_menu "Data removal" "What should happen to persistent volumes?" \
        keep "Keep all data volumes (default)" \
        db "Remove only the PostgreSQL volume" \
        all "Remove ALL SealForge volumes (destructive)") || return 0
    case "$data_choice" in
        keep|db|all) ;;
        *) warn "Unknown data removal choice: $data_choice"; return 0 ;;
    esac

    if [[ "$data_choice" != "keep" ]]; then
        local confirmation
        confirmation=$(tui_input "Destructive action" "Type DESTROY to confirm $data_choice data removal." "") || return 0
        [[ "$confirmation" == "DESTROY" ]] || { tui_msg "Cancelled" "Data removal cancelled."; return 0; }
    fi

    info "Stopping containers ..."
    if ! run compose down --remove-orphans; then
        warn "Compose down reported an error; verifying label-scoped containers."
    fi

    if [[ "$DRY_RUN" != "true" ]]; then
        local remaining
        remaining="$(docker ps -aq --filter "label=com.docker.compose.project=$PROJECT_NAME" 2>/dev/null || true)"
        if [[ -n "$remaining" ]]; then
            die "Containers remain after compose down. Refusing to remove volumes.
Inspect: docker ps -a --filter label=com.docker.compose.project=$PROJECT_NAME"
        fi
    fi

    if [[ "$data_choice" == "db" || "$data_choice" == "all" ]]; then
        remove_volumes "$data_choice"
    fi

    if [[ "$HOTPLUG_INSTALLED" == "true" && -f "$DEPLOY_DIR/deploy/scripts/sealforge-hotplug-install.sh" ]]; then
        if tui_yesno "USB hotplug" "Remove the udev/systemd hotplug chain installed for this deployment?"; then
            run bash "$DEPLOY_DIR/deploy/scripts/sealforge-hotplug-install.sh" uninstall || warn "Hotplug removal failed."
            HOTPLUG_INSTALLED=false
        fi
    fi

    save_state

    if [[ "$(realpath -e "$SCRIPT_DIR" 2>/dev/null || true)" == "$(realpath -m "$DEPLOY_DIR" 2>/dev/null || true)" ]]; then
        info "Deployment directory kept: the TUI is running from it. Run from the checkout to remove it."
    elif tui_yesno "Deployment files" "Remove the deployment directory $DEPLOY_DIR?

This deletes .env, certificates, PKCS#11 modules and trust files in that directory."; then
        local confirmation
        confirmation=$(tui_input "Delete directory" "Type DELETE to remove $DEPLOY_DIR." "") || return 0
        if [[ "$confirmation" == "DELETE" ]]; then
            local depth
            assert_separate_dirs
            depth="$(awk -F/ '{print NF-1}' <<<"$DEPLOY_REAL")"
            ((depth >= 2)) || die "Refusing to remove a top-level directory: $DEPLOY_REAL"
            [[ ! -L "$DEPLOY_DIR" ]] || die "Refusing to remove a symlinked deployment directory: $DEPLOY_DIR"
            if [[ "$DRY_RUN" == "true" ]]; then
                dim "[DRY-RUN] Would remove $DEPLOY_REAL"
            else
                rm -rf -- "$DEPLOY_REAL"
                ok "Deployment directory removed."
            fi
        else
            info "Directory kept."
        fi
    fi

    ok "Uninstall complete. Data mode: $data_choice."
}

cmd_setup_admin() {
    [[ "$DRY_RUN" == "true" || -f "$STATE_FILE" ]] || {
        tui_msg "Not installed" "Install SealForge before setting up its first administrator."
        return 0
    }
    assert_deploy_trust
    if ! run compose exec sealforge-web dotnet /app/SealForge.Web.dll setup-admin; then
        warn "Administrator setup did not finish. Use Set up first administrator to retry."
        return 0
    fi
    [[ "$DRY_RUN" == "true" ]] && return 0

    tui_msg "MFA is not enrolled yet" "The first administrator exists, but MFA is not enrolled yet.

Until MFA is enrolled, the account password alone can start MFA enrollment.
If someone who learns the password signs in first, they would enroll their own
authenticator and take over the account.

Do it now:
  1. Open ${VALUES[SEALFORGE_PUBLIC_URL]} on a trusted device and network.
  2. Sign in as the new administrator to enroll MFA.
  3. Save the recovery codes, then sign in again with password + TOTP.

Run 'Set up first administrator' again only to retry an interrupted creation."
}

cmd_upgrade() {
    # Update running SealForge stack from Docker Hub using a pinned release tag.
    # Requires SOURCE=hub, explicit confirmation, and operator-provided digests.
    #
    # Flow: query GitHub Releases for latest stable tag → compare versions →
    # prompt operator for three digests from protected register → validate → deploy.
    #
    # We never write SEALFORGE_IMAGE_VERSION=latest. The target SemVer tag is
    # written to .env so that normal TUI actions (reconfigure, redeploy) use it.

    [[ -f "$STATE_FILE" ]] || { tui_msg "Not installed" "No TUI deployment was found at $DEPLOY_DIR."; return 0; }
    assert_deploy_trust
    preflight
    init_values

    # 1. Hub-mode gate.
    if [[ "$SOURCE" != "hub" ]]; then
        tui_msg "Upgrade unavailable" "Upgrade from Docker Hub is only available for Docker Hub deployments.

Current source: $SOURCE

Switch to Docker Hub under Update environment settings first."
        return 0
    fi

    # 2. Current version from .env.
    local current_version="${VALUES[SEALFORGE_IMAGE_VERSION]:-}"

    # 3. Query GitHub Releases API for latest stable release tag.
    # Pick first published, non-draft release from the JSON array.
    local github_release_tag=""
    local gh_body
    gh_body="$(curl -fsSL --max-time 15 \
        "https://api.github.com/repos/SealForgeProject/sealforge/releases?per_page=100" 2>/dev/null || true)"
    if [[ -n "$gh_body" ]]; then
        github_release_tag="$(printf '%s' "$gh_body" \
            | python3 -c '
import json, sys
try:
    releases = json.load(sys.stdin)
except Exception:
    sys.exit(1)
for r in releases:
    if r.get("draft") or not r.get("published_at"):
        continue
    tag = r.get("tag_name", "")
    if tag and not r.get("prerelease"):
        print(tag)
        sys.exit(0)
sys.exit(1)
' 2>/dev/null || true)"
    fi
    # Abort on API failure — no target_tag=unknown.
    if [[ -z "$github_release_tag" ]]; then
        tui_msg "GitHub API error" "Could not query GitHub Releases API.
Check network connectivity and retry.
No changes were made to your deployment."
        return 1
    fi

    # 4. If target tag equals installed version, report current and exit.
    if [[ -n "$current_version" && -n "$github_release_tag" && "$current_version" == "$github_release_tag" ]]; then
        tui_msg "Already up to date" "Your deployment is already on the latest release tag.

Current version: $current_version
Latest release:  $github_release_tag

No update is available."
        return 0
    fi

    # 5. Validate SemVer and check for downgrade.
    if [[ -n "$SCRIPT_DIR" && -f "$SCRIPT_DIR/tests/ci/version-grammar.sh" ]]; then
        # shellcheck disable=SC1091
        . "$SCRIPT_DIR/tests/ci/version-grammar.sh"
    fi
    if [[ -n "$current_version" ]] && declare -F is_strict_semver >/dev/null 2>&1; then
        is_strict_semver "$current_version" || current_version=""
    elif [[ -n "$current_version" ]]; then
        local semver_pattern='^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$'
        [[ "$current_version" =~ $semver_pattern ]] || current_version=""
    fi
    if [[ -n "$github_release_tag" ]] && declare -F is_strict_semver >/dev/null 2>&1; then
        if ! is_strict_semver "$github_release_tag"; then
            tui_msg "Invalid release tag" "GitHub returned an invalid tag: $github_release_tag
Expected format: v<MAJOR>.<MINOR>.<PATCH>
No changes were made."
            return 1
        fi
    elif [[ -n "$github_release_tag" ]]; then
        local semver_pattern='^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$'
        if [[ ! "$github_release_tag" =~ $semver_pattern ]]; then
            tui_msg "Invalid release tag" "GitHub returned an invalid tag: $github_release_tag
Expected format: v<MAJOR>.<MINOR>.<PATCH>
No changes were made."
            return 1
        fi
    fi

    # Reject downgrade when we can compare.
    if [[ -n "$current_version" ]]; then
        if ! version_ge "${github_release_tag#v}" "${current_version#v}"; then
            tui_msg "Downgrade detected" "The GitHub release tag ($github_release_tag) is older than your
installed version ($current_version).

Only newer releases are offered. No changes were made."
            return 0
        fi
    fi

    # Major version bump warning (only when first SemVer number increases).
    if [[ -n "$current_version" ]]; then
        local current_major="${current_version#v}"
        current_major="${current_major%%.*}"
        local latest_major="${github_release_tag#v}"
        latest_major="${latest_major%%.*}"

        if [[ -n "$latest_major" && "$latest_major" != "$current_major" ]] && \
           (( 10#$latest_major > 10#$current_major )); then
            if ! tui_yesno "Major version bump detected" \
                "Current version: $current_version
Latest GitHub release: $github_release_tag

This is a major version bump. Review the release notes before proceeding.

Release notes: https://github.com/SealForgeProject/sealforge/releases/tag/$github_release_tag

Do you want to continue with the upgrade?" ; then
                tui_msg "Upgrade cancelled" "No changes were made."
                return 0
            fi
        fi
    elif [[ -z "$current_version" ]]; then
        if ! tui_yesno "Version unknown" "Current release tag is not recorded in .env.

We cannot compare versions. The upgrade will still update images to the latest
available release. Review the release notes at
https://github.com/SealForgeProject/sealforge/releases/tag/$github_release_tag

Continue?"; then
            tui_msg "Upgrade cancelled" "No changes were made."
            return 0
        fi
    fi

    # 6. Save original values for rollback BEFORE any prompting.
    local orig_version="${VALUES[SEALFORGE_IMAGE_VERSION]:-}"
    local orig_web_digest="${VALUES[SEALFORGE_WEB_IMAGE_DIGEST]:-}"
    local orig_worker_digest="${VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]:-}"
    local orig_nginx_digest="${VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]:-}"

    local target_tag="${github_release_tag}"
    tui_msg "Digest collection" "The latest release tag is: $target_tag

The protected release register is not publicly accessible. Please provide
the three SHA-256 digests from the protected register for this release.

Target tag is locked to: $target_tag"

    # Lock the target tag in .env.
    VALUES[SEALFORGE_IMAGE_VERSION]="$target_tag"

    # Prompt digests (reuse the same validation as prompt_hub_inputs).
    # Digest inputs blank by default.
    local key digest
    for key in SEALFORGE_WEB_IMAGE_DIGEST SEALFORGE_WORKER_IMAGE_DIGEST SEALFORGE_NGINX_IMAGE_DIGEST; do
        while :; do
            local current_val="${VALUES[$key]:-}"
            digest=$(tui_input "$(setting_label "$key")" "$(setting_help "$key")

Target tag: $target_tag

Enter the digest from the protected register." "") || return 1
            validate_setting "$key" "$digest" && break
        done
        VALUES["$key"]="$digest"
    done

    # 7. Validate via verify_hub_images() before deploying.
    if ! verify_hub_images; then
        tui_msg "Digest validation failed" "The provided digests did not pass the production preflight.

No changes were made to your deployment. Check the digests and retry."
        # Restore original values on failure.
        VALUES[SEALFORGE_IMAGE_VERSION]="$orig_version"
        VALUES[SEALFORGE_WEB_IMAGE_DIGEST]="$orig_web_digest"
        VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]="$orig_worker_digest"
        VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]="$orig_nginx_digest"
        return 0
    fi

    # 8. Show what will change and require confirmation.
    local diff_lines="The following images will be updated:
"
    diff_lines+="  target tag: ${orig_version:-unknown} -> $target_tag
"
    if [[ -n "$orig_web_digest" ]]; then
        diff_lines+="  web:    ${orig_web_digest:0:16}… -> ${VALUES[SEALFORGE_WEB_IMAGE_DIGEST]:0:16}…
"
    fi
    if [[ -n "$orig_worker_digest" ]]; then
        diff_lines+="  worker: ${orig_worker_digest:0:16}… -> ${VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]:0:16}…
"
    fi
    if [[ -n "$orig_nginx_digest" ]]; then
        diff_lines+="  nginx:  ${orig_nginx_digest:0:16}… -> ${VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]:0:16}…
"
    fi
    diff_lines+="

This will pull new images and redeploy the stack. Your .env credentials,
certificates, PKCS#11 modules, CA trust files, project name and volumes
are preserved. Containers will be briefly interrupted."

    if ! tui_yesno "Confirm upgrade" "$diff_lines" ; then
        tui_msg "Upgrade cancelled" "No changes were made."
        # Restore original values.
        VALUES[SEALFORGE_IMAGE_VERSION]="$orig_version"
        VALUES[SEALFORGE_WEB_IMAGE_DIGEST]="$orig_web_digest"
        VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]="$orig_worker_digest"
        VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]="$orig_nginx_digest"
        return 0
    fi

    # Write the new pin set. Keep the previous values in memory for rollback.
    local env_backup=""
    if [[ "$DRY_RUN" != "true" ]]; then
        env_backup="$(mktemp "${TMPDIR:-/tmp}/sealforge-env.XXXXXX")"
        cp "$ENV_FILE" "$env_backup"
    fi
    write_env_file
    save_state

    # Pull and redeploy. Roll back .env on pull or startup failure.
    info "Pulling new images from Docker Hub ..."
    if [[ "$DRY_RUN" == "true" ]]; then
        dim "[DRY-RUN] Would pull and redeploy with updated images."
        migrate_legacy_tls || return 1
        ok "Dry run upgrade complete. No host changes were made."
        return 0
    fi

    if ! run compose pull; then
        warn "Image pull failed. Rolling back .env to the previous state."
        VALUES[SEALFORGE_IMAGE_VERSION]="$orig_version"
        VALUES[SEALFORGE_WEB_IMAGE_DIGEST]="$orig_web_digest"
        VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]="$orig_worker_digest"
        VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]="$orig_nginx_digest"
        write_env_file
        save_state
        warn "Check Docker Hub access and credentials, then retry."
        return 1
    fi

    # The new nginx image carries the TLS store helper. Migrate the removed
    # SEALFORGE_TLS_MODE setting before the stack is recreated.
    if ! migrate_legacy_tls; then
        warn "Legacy TLS certificate migration failed. Rolling back .env to the previous state."
        cp -f "$env_backup" "$ENV_FILE"
        chmod 600 "$ENV_FILE"
        rm -f "$env_backup"
        warn "No deployment change was made."
        return 1
    fi
    rm -f "$env_backup"

    info "Redeploying the stack ..."
    if ! run compose up -d --remove-orphans; then
        warn "Compose redeploy failed. Rolling back .env to the previous state."
        VALUES[SEALFORGE_IMAGE_VERSION]="$orig_version"
        VALUES[SEALFORGE_WEB_IMAGE_DIGEST]="$orig_web_digest"
        VALUES[SEALFORGE_WORKER_IMAGE_DIGEST]="$orig_worker_digest"
        VALUES[SEALFORGE_NGINX_IMAGE_DIGEST]="$orig_nginx_digest"
        write_env_file
        save_state
        warn "Check the logs and retry."
        return 1
    fi

    if wait_health; then
        ok "Upgrade complete. Running version: ${VALUES[SEALFORGE_IMAGE_VERSION]:-unknown}"
    else
        warn "Health check did not pass after upgrade. Recent service status:"
        compose ps || true
        warn "Inspect logs from the main menu. The deployment was kept for troubleshooting."
        return 1
    fi
}

# --- main menu ---------------------------------------------------------

main_menu() {
    local install_label="Install / reconfigure"
    local -a backup_action=(restore_install "Install from system backup")
    if [[ -f "$STATE_FILE" ]]; then
        install_label="Reconfigure deployment"
        backup_action=(system_backup "System backup / restore")
    fi
    local choice
    choice=$(tui_menu "Main menu" "SealForge at $DEPLOY_DIR

Project: $PROJECT_NAME   Source: $SOURCE   USB: $USB" \
        install "$install_label" \
        "${backup_action[@]}" \
        settings "Update environment settings" \
        upgrade "Upgrade from Docker Hub (pinned tag)" \
        status "Status and health" \
        logs "Show logs" \
        setupadmin "Set up first administrator" \
        tls "TLS certificate (status / import / CSR)" \
        restart "Restart nginx + web" \
        sync "Sync deployment files from source" \
        uninstall "Uninstall / remove data" \
        quit "Exit") || return 1
    case "$choice" in
        install) cmd_install ;;
        system_backup) cmd_system_backup ;;
        restore_install) cmd_restore_system_backup ;;
        settings) cmd_settings ;;
        upgrade) cmd_upgrade ;;
        status) cmd_status ;;
        logs) cmd_logs ;;
        setupadmin) cmd_setup_admin ;;
        tls) cmd_tls_menu ;;
        restart) cmd_restart_proxy ;;
        sync) sync_deploy_files ;;
        uninstall) cmd_uninstall ;;
        quit) return 1 ;;
    esac
    return 0
}

# --- self-test ---------------------------------------------------------

self_test() {
    local failures=0
    local key var

    printf 'SealForge TUI self-test\n'
    for key in "${ENV_KEYS[@]}"; do
        [[ -n "$(setting_label "$key")" ]] || { err "Missing label for $key"; failures=$((failures + 1)); }
    done

    local -a compose_files=()
    for key in "$SCRIPT_DIR"/docker-compose.yml "$SCRIPT_DIR"/docker-compose.prod.yml "$SCRIPT_DIR"/docker-compose.usb.yml; do
        if [[ -f "$key" ]]; then
            compose_files+=("$key")
        fi
    done
    ((${#compose_files[@]} > 0)) || { err "No Compose files found next to $SCRIPT_PATH"; failures=$((failures + 1)); }

    local vars
    vars="$(grep -hv '^[[:space:]]*#' "${compose_files[@]}" \
        | grep -oE '\$\{[A-Z_][A-Z0-9_]*' \
        | sed 's/^${//' \
        | sort -u)"
    while IFS= read -r var; do
        [[ -n "$var" ]] || continue
        if ! is_env_key "$var"; then
            err "Compose variable not exposed by the TUI: $var"
            failures=$((failures + 1))
        fi
    done <<<"$vars"

    local fn
    for fn in tui_msg tui_yesno tui_input tui_password tui_menu tui_text \
        preflight init_values settings_menu write_env_file deploy_stack \
        prompt_hub_inputs assert_separate_dirs check_project_collision \
        assert_deploy_trust sync_deploy_files cmd_uninstall cmd_upgrade cmd_setup_admin \
        cmd_system_backup cmd_restore_system_backup \
        install_tls_inputs migrate_legacy_tls tls_apply_and_verify cmd_tls_menu; do
        declare -F "$fn" >/dev/null || { err "Missing function: $fn"; failures=$((failures + 1)); }
    done

    if [[ -f "$SCRIPT_DIR/.env.example" ]]; then
        for key in "${ENV_KEYS[@]}"; do
            grep -qE "^#?[[:space:]]*$key=" "$SCRIPT_DIR/.env.example" \
                || { err "Missing .env.example entry: $key"; failures=$((failures + 1)); }
        done
    fi

    version_ge 2.24.4 2.24.4 || { err "version_ge rejected an equal version"; failures=$((failures + 1)); }
    version_ge 2.25.0 2.24.4 || { err "version_ge rejected a newer minor version"; failures=$((failures + 1)); }
    version_ge v5.7.1 2.24.4 || { err "version_ge rejected a newer major version"; failures=$((failures + 1)); }
    if version_ge 2.24.3 2.24.4; then
        err "version_ge accepted an older patch version"
        failures=$((failures + 1))
    fi

    # SEALFORGE_HTTPS_PORT validation: valid values
    validate_setting SEALFORGE_HTTPS_PORT "443" || { err "default port 443 rejected"; failures=$((failures + 1)); }
    validate_setting SEALFORGE_HTTPS_PORT "1" || { err "port 1 rejected"; failures=$((failures + 1)); }
    validate_setting SEALFORGE_HTTPS_PORT "65535" || { err "port 65535 rejected"; failures=$((failures + 1)); }
    validate_setting SEALFORGE_HTTPS_PORT "0443" || { err "leading-zero port 0443 rejected"; failures=$((failures + 1)); }
    validate_setting SEALFORGE_HTTPS_PORT "00001" || { err "leading-zero port 00001 rejected"; failures=$((failures + 1)); }
    validate_setting SEALFORGE_HTTPS_PORT "08" || { err "port 08 (leading zero, base-10) rejected"; failures=$((failures + 1)); }

    # SEALFORGE_HTTPS_PORT validation: rejected values
    local rejected
    for rejected in "" "0" "65536" "-1" "abc" "443.0" " 443" "443 " "99999" "0065536" "100000" "00000000001"; do
        if validate_setting SEALFORGE_HTTPS_PORT "$rejected"; then
            err "port '$rejected' should have been rejected"
            failures=$((failures + 1))
        fi
    done

    if ((failures > 0)); then
        err "Self-test failed with $failures problem(s)."
        return 1
    fi
    ok "Self-test passed: $((${#ENV_KEYS[@]})) settings, ${#compose_files[@]} Compose files."
}

# --- entrypoint --------------------------------------------------------

while (($#)); do
    case "$1" in
        --dir)
            [[ $# -ge 2 ]] || die "--dir requires a path."
            DEPLOY_DIR="$2"; DIR_EXPLICIT=true; shift 2 ;;
        --dry-run)
            DRY_RUN=true; shift ;;
        --self-test)
            SELF_TEST=true; shift ;;
        --help|-h)
            usage; exit 0 ;;
        *)
            die "Unknown option: $1 (use --help)" ;;
    esac
done

[[ "$DEPLOY_DIR" == /* && "$DEPLOY_DIR" != "/" ]] || die "Deployment directory must be an absolute non-root path."
ENV_FILE="$DEPLOY_DIR/$ENV_FILE_NAME"
STATE_FILE="$DEPLOY_DIR/$STATE_FILE_NAME"

detect_platform

if [[ "$SELF_TEST" == "true" ]]; then
    self_test
    exit $?
fi

if [[ "$DRY_RUN" != "true" ]] && ((EUID != 0)); then
    command -v sudo >/dev/null 2>&1 || die "Run as root (sudo is not available)."
    exec sudo -E bash "$SCRIPT_PATH" "${ORIGINAL_ARGS[@]}"
fi

if [[ "$DRY_RUN" != "true" ]]; then
    command -v flock >/dev/null 2>&1 || die "flock is required to lock the SealForge manager."
    manager_lock_dir=/run/sealforge-tui
    mkdir -m 0700 "$manager_lock_dir" 2>/dev/null || true
    [[ ! -L "$manager_lock_dir" && -d "$manager_lock_dir" &&
        "$(stat -c '%u:%a' "$manager_lock_dir")" == "0:700" ]] || die "Unsafe manager lock directory."
    exec {MANAGER_LOCK}>"$manager_lock_dir/manager.lock"
    flock -n "$MANAGER_LOCK" || die "Another SealForge manager is running."
fi

detect_tui

if [[ -f "$STATE_FILE" ]]; then
    load_state
fi

if [[ "$DRY_RUN" != "true" ]]; then
    mkdir -p "$DEPLOY_DIR" 2>/dev/null || true
fi

while main_menu; do :; done
