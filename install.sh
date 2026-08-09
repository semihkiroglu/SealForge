#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge installer — verified-bundle deployment
#
# LOW tier (SHA-256 manifest): version/commit-pinned single tarball
# with pinned SHA-256 manifest. Script and all sub-artifacts run from
# the same digest set.
#
# MEDIUM tier (signature check) is a planned upgrade: the VERIFY_SIGNATURE
# function below is a drop-in point for minisign/cosign verification.
#
# Usage:
#   curl -fsSL <release-url>/install.sh | bash
#   bash install.sh --local          # local checkout mode (dev only)

readonly SCRIPT_NAME="${0##*/}"
readonly PROJECT_NAME="sealforge"
readonly INSTALL_STATE_DIR="/etc/sealforge"
readonly INSTALL_STATE_FILE="${INSTALL_STATE_DIR}/install-state"

# --- helpers -----------------------------------------------------------

err() { printf '\033[31mERROR:\033[0m %s\n' "$*" >&2; exit 1; }
warn() { printf '\033[33mWARN:\033[0m  %s\n' "$*" >&2; }
info() { printf '\033[36mINFO:\033[0m  %s\n' "$*"; }
ok()   { printf '\033[32mOK:\033[0m    %s\n' "$*"; }
dim()  { printf '\033[2m%s\n' "$*"; }

usage() {
    cat <<EOF
SealForge installer — verified-bundle deployment via Docker Compose.

Usage:
  curl -fsSL <release-url>/install.sh | bash
  bash install.sh --local [PATH]       # local checkout mode (dev only)

Options:
  --dry-run         Print what would happen without making changes.
  --yes             Accept all defaults non-interactively (no USB, no env prompts).
  --no-usb          Skip USB token hotplug chain even in interactive mode.
  --local [PATH]    Use local checkout at PATH (default: current directory).
                    Requires --local (repo must be clean, commit verified).
  --allow-unhealthy Continue even if health check fails (default: fail-closed).
  --help, -h        Show this help.

The installer downloads a version-pinned, digest-verified release bundle
into a secure staging directory. No files from the current working
directory are trusted or executed without verification.

No PIN, no password, no secret is ever collected or written to disk.
EOF
}

# --- preflight ---------------------------------------------------------

needs_sudo_write() {
    local dir="$1"
    [[ -w "$dir" ]] && return 1
    return 0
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
        arm64)          ok "Architecture: arm64 (aarch64)" ;;
        *)              err "Unsupported architecture: $arch. SealForge supports x86_64 and arm64 only." ;;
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

# --- SHA-256 manifest verification ------------------------------------

# LOW tier: download the SHA-256 manifest for the release bundle and
# verify every file in the staging directory against it.
#
# MEDIUM tier hook: set SEALFORGE_PUBKEY to a minisign public key
# path, and VERIFY_SIGNATURE will check the manifest signature
# before trusting its contents.
#
# HIGH tier hook (future): SEALFORGE_COSIGN_PUBKEY for cosign verification.
VERIFY_SIGNATURE() {
    local manifest_file="$1"

    # MEDIUM tier — minisign verification
    if [[ -z "${SEALFORGE_PUBKEY:-}" ]]; then
        # LOW tier: no signature check — only SHA-256 manifest
        return 0
    fi

    # Pubkey is set — verification is MANDATORY. Fail on any issue.
    if ! command -v minisign >/dev/null 2>&1; then
        err "SEALFORGE_PUBKEY is set but minisign is not installed.
  Install minisign: https://jedisct1.github.io/minisign/"
    fi

    if [[ ! -f "$SEALFORGE_PUBKEY" ]]; then
        err "SEALFORGE_PUBKEY file not found: $SEALFORGE_PUBKEY
  The public key is required for signature verification."
    fi

    # The signature file is expected alongside the manifest
    local sig_file="${manifest_file}.minisig"
    if [[ ! -f "$sig_file" ]]; then
        err "Manifest signature file not found: $sig_file
  Expected a minisign signature alongside the manifest."
    fi

    # Run minisign verification — fail on any non-zero exit
    if minisign -V -x "$sig_file" -p "$SEALFORGE_PUBKEY" -m "$manifest_file" 2>&1; then
        return 0
    else
        err "Manifest signature verification FAILED — the manifest may have been tampered with."
    fi
}

# Verify manifest signature BEFORE downloading any artifacts (F2/F3 fix).
# This catches tampered manifests before any artifact is fetched.
verify_manifest_signature() {
    local manifest_file="$1"

    if [[ -n "${SEALFORGE_PUBKEY:-}" ]]; then
        VERIFY_SIGNATURE "$manifest_file" || err "Manifest signature verification FAILED"
        ok "Manifest signature verified."
    fi
}

verify_manifest() {
    local manifest_file="$1"
    local staging_dir="$2"

    info "Verifying bundle integrity (SHA-256 manifest) ..."

    # Signature verification is done BEFORE download via verify_manifest_signature.
    # Here we only verify file hashes against the manifest.

    # Verify every file in staging_dir against the manifest
    local failures=0
    while IFS='  ' read -r digest filepath; do
        [[ -z "$digest" || -z "$filepath" ]] && continue
        # Remove leading './' if present (GNU sha256sum format)
        filepath="${filepath#./}"
        local target="$staging_dir/$filepath"
        if [[ ! -f "$target" ]]; then
            warn "Manifest entry not found in bundle: $filepath"
            failures=$((failures + 1))
            continue
        fi
        local actual
        actual="$(sha256sum "$target" | awk '{print $1}')"
        if [[ "$actual" != "$digest" ]]; then
            warn "Digest mismatch: $filepath"
            dim "  expected: $digest"
            dim "  actual:   $actual"
            failures=$((failures + 1))
        fi
    done < "$manifest_file"

    if (( failures > 0 )); then
        err "Bundle verification FAILED — $failures file(s) did not match the manifest."
    fi
    ok "All files verified against manifest."
}

# --- bundle download ---------------------------------------------------

download_bundle() {
    local staging_dir="$1"
    local version="${SEALFORGE_VERSION:-v1.0.0-beta.3}"

    info "Downloading SealForge release bundle (version: $version) ..."

    # Download manifest
    local manifest_url="https://raw.githubusercontent.com/semihkiroglu/SealForge/${version}/install-manifest.sha256"
    local manifest_file="$staging_dir/install-manifest.sha256"

    if ! curl -fsSL --max-time 60 -o "$manifest_file" "$manifest_url"; then
        err "Failed to download manifest from $manifest_url
  For private repositories, set GITHUB_TOKEN and use the API:
    curl -H 'Authorization: token \$GITHUB_TOKEN' -o install-manifest.sha256 \\
      https://api.github.com/repos/semihkiroglu/SealForge/contents/install-manifest.sha256?ref=${version}"
    fi

    # Verify manifest signature if pubkey is set (MEDIUM tier)
    verify_manifest_signature "$manifest_file"

    # Download release tarball — primary artifact (F2 fix)
    local tarball_name="sealforge-${version}.tar.gz"
    local tarball_url="https://raw.githubusercontent.com/semihkiroglu/SealForge/${version}/${tarball_name}"
    local tarball_file="$staging_dir/${tarball_name}"

    info "Downloading release tarball: $tarball_name ..."
    if ! curl -fsSL --max-time 300 -o "$tarball_file" "$tarball_url"; then
        err "Failed to download release tarball from $tarball_url
  The release tarball is required. For private repositories, use GITHUB_TOKEN or
  download the tarball manually from the GitHub releases page.
  For local development, use: bash install.sh --local /path/to/repo"
    fi

    # Verify tarball hash against manifest
    local expected_hash
    expected_hash="$(grep -E "[0-9a-f]{64}  ${tarball_name}$" "$manifest_file" | awk '{print $1}' || true)"
    if [[ -z "$expected_hash" ]]; then
        err "Tarball hash not found in manifest for $tarball_name"
    fi

    local actual_hash
    actual_hash="$(sha256sum "$tarball_file" | awk '{print $1}')"
    if [[ "$actual_hash" != "$expected_hash" ]]; then
        err "Tarball hash mismatch:
  expected: $expected_hash
  actual:   $actual_hash
  The release tarball may have been tampered with or corrupted."
    fi

    ok "Tarball hash verified: ${actual_hash:0:16}..."

    # Extract tarball into staging directory
    info "Extracting release tarball ..."
    if ! tar -xzf "$tarball_file" -C "$staging_dir"; then
        err "Failed to extract release tarball."
    fi

    # Verify key files after extraction (secondary integrity check)
    verify_manifest "$manifest_file" "$staging_dir"

    # Clean up tarball to save space
    rm -f "$tarball_file"

    ok "Bundle downloaded and verified in $staging_dir"
}

# --- .env safe updater (Finding 2 fix) ---------------------------------

# Validate a single env value — field-specific rules.
# All fields reject CR, LF, and other control characters.
# Key names match actual .env variable names (F4 fix).
validate_env_value() {
    local field="$1"
    local value="$2"

    # Reject control characters (0x00-0x1F, except tab; 0x7F)
    if printf '%s' "$value" | grep -qP '[\x00-\x08\x0A-\x1F\x7F]'; then
        err "$field: contains control characters (rejected for security)"
    fi

    case "$field" in
        WORKER_CERT_THUMBPRINT)
            # Must be exactly 40 hex characters
            if [[ ! "$value" =~ ^[0-9a-fA-F]{40}$ ]]; then
                err "Certificate thumbprint must be exactly 40 hex characters (got: '$value')"
            fi
            ;;
        PKCS11_SLOT)
            # Numeric slot ID (0-9999) or empty
            if [[ -n "$value" && ! "$value" =~ ^[0-9]{1,4}$ ]]; then
                err "PKCS#11 slot must be a numeric ID 0-9999 (got: '$value')"
            fi
            ;;
        PKCS11_MODULE|PKCS11_EXTRA_LIBS)
            # Absolute container paths — allow alphanumeric, /, ., -, _, comma (for libs)
            if [[ ! "$value" =~ ^/[a-zA-Z0-9/._,\ -]+$ ]]; then
                err "$field: must be an absolute container path (got: '$value')"
            fi
            ;;
        WORKER_CERT_LABEL)
            # Free-form but no control characters (already checked above)
            ;;
        *)
            err "Unknown env field: $field"
            ;;
    esac
}

# Write a single key=value into .env safely.
# - Replaces commented (# KEY=) OR active (KEY=) lines exactly once
# - Appends if missing
# - Uses temp file + atomic rename under umask 077
# - Post-write verifies key count and value
safe_env_write() {
    local env_file="$1"
    local key="$2"
    local value="$3"

    [[ -z "$value" ]] && return 0

    validate_env_value "$key" "$value"

    local tmpfile
    tmpfile="$(mktemp)"

    local found=false
    local replaced=false
    local count_before=0
    local count_after=0

    # Count existing lines (both commented and active)
    count_before="$(grep -cE "^(# ?)?${key}=" "$env_file" 2>/dev/null || echo 0)"

    while IFS= read -r line; do
        if [[ "$line" =~ ^[[:space:]]*#?[[:space:]]*${key}= ]] && [[ "$found" == false ]]; then
            # Replace first match (commented or active)
            printf '%s=%s\n' "$key" "$value" >> "$tmpfile"
            found=true
            replaced=true
        elif [[ "$line" =~ ^[[:space:]]*#?[[:space:]]*${key}= ]] && [[ "$found" == true ]]; then
            # Comment out duplicates — keep as comment
            if [[ "$line" =~ ^[[:space:]]*# ]]; then
                printf '%s\n' "$line" >> "$tmpfile"
            else
                printf '# %s\n' "$line" >> "$tmpfile"
            fi
        else
            printf '%s\n' "$line" >> "$tmpfile"
        fi
    done < "$env_file"

    # Append if key was not found at all
    if [[ "$found" == false ]]; then
        printf '%s=%s\n' "$key" "$value" >> "$tmpfile"
    fi

    # Atomic rename with restricted permissions
    chmod 600 "$tmpfile"
    mv "$tmpfile" "$env_file"

    # Post-write verify
    if [[ "$replaced" == false && "$count_before" -eq 0 ]]; then
        # New key — verify exactly one active line exists
        count_after="$(grep -cE "^${key}=" "$env_file" 2>/dev/null || echo 0)"
        if (( count_after != 1 )); then
            err "Post-write verification FAILED: expected 1 active '$key=' line, found $count_after"
        fi
    else
        # Replaced — verify exactly one active line exists
        count_after="$(grep -cE "^${key}=" "$env_file" 2>/dev/null || echo 0)"
        if (( count_after != 1 )); then
            err "Post-write verification FAILED: expected 1 active '$key=' line, found $count_after"
        fi
    fi

    # Verify the actual value
    local actual_value
    actual_value="$(grep -E "^${key}=" "$env_file" | head -1 | cut -d= -f2-)"
    if [[ "$actual_value" != "$value" ]]; then
        err "Post-write verification FAILED: value mismatch for $key (expected '$value', got '$actual_value')"
    fi

    return 0
}

# --- env config (interactive) -----------------------------------------

prompt_env_config() {
    local staging_dir="$1"

    if [[ "${YES_MODE:-false}" == "true" ]]; then
        info "Non-interactive mode — skipping env-based token configuration."
        return 0
    fi

    # Must have a TTY for interactive input (use /dev/tty explicitly)
    if [[ ! -t 0 ]]; then
        if [[ -e /dev/tty ]]; then
            exec </dev/tty
        else
            warn "No TTY available — skipping interactive prompts."
            dim "  Use --yes for non-interactive mode, or run with a terminal."
            return 0
        fi
    fi

    echo ""
    info "Env-based token configuration (optional — press Enter to skip each)."
    dim "  These values are written into .env and read by the worker on startup."
    dim "  You can also configure tokens later via Admin → Tokens in the UI."
    dim "  PKCS11_MODULE is NOT asked — OpenSC is the default and works with most USB tokens."
    dim "  Only set a PKCS#11 module path if you use a vendor-specific module."
    echo ""

    local slot cert_label thumbprint extra_libs vendor_module
    read -r -p "  PKCS#11 Slot (leave empty for auto-detect): " slot
    read -r -p "  Certificate Label / CKA_LABEL: " cert_label
    read -r -p "  Certificate Thumbprint (SHA-1, 40 hex): " thumbprint
    read -r -p "  Vendor PKCS#11 extra libs — comma separated (optional): " extra_libs
    read -r -p "  Vendor PKCS#11 module path override (optional, OpenSC is the default): " vendor_module

    if [[ -n "$slot" || -n "$cert_label" || -n "$thumbprint" || -n "$extra_libs" || -n "$vendor_module" ]]; then
        echo ""
        info "Writing token configuration to .env ..."
        local env_file="$staging_dir/.env"

        [[ -n "$slot" ]]          && safe_env_write "$env_file" "PKCS11_SLOT" "$slot"
        [[ -n "$cert_label" ]]    && safe_env_write "$env_file" "WORKER_CERT_LABEL" "$cert_label"
        [[ -n "$thumbprint" ]]    && safe_env_write "$env_file" "WORKER_CERT_THUMBPRINT" "$thumbprint"
        [[ -n "$extra_libs" ]]    && safe_env_write "$env_file" "PKCS11_EXTRA_LIBS" "$extra_libs"
        [[ -n "$vendor_module" ]] && safe_env_write "$env_file" "PKCS11_MODULE" "$vendor_module"

        ok "Token configuration written."
    else
        info "All token fields skipped — you can configure a token later in the Admin UI."
    fi
}

# --- .env file setup ---------------------------------------------------

setup_env_file() {
    local staging_dir="$1"
    local env_file="$staging_dir/.env"

    if [[ -f "$env_file" ]]; then
        info ".env already exists at $staging_dir — will not overwrite."
        # Check permissions on existing .env
        local perms
        perms="$(stat -c '%a' "$env_file" 2>/dev/null || echo '000')"
        if [[ "$perms" != "600" ]]; then
            warn "Existing .env has permissions $perms (should be 600)."
            info "Fixing permissions ..."
            run_cmd chmod 600 "$env_file"
        fi
        return 0
    fi

    local env_example="$staging_dir/.env.example"
    if [[ ! -f "$env_example" ]]; then
        err ".env.example not found in staging directory. The release bundle may be incomplete."
    fi

    run_cmd install -m 600 "$env_example" "$env_file"
    ok "Created .env from .env.example (permissions: 600)"
    dim "  INTERNAL_API_SECRET is auto-provisioned by sealforge-secret-init — no manual setup needed."
}

# --- openSC path discovery ---------------------------------------------

discover_opensc_path() {
    # Return a candidate PKCS#11 module path for OpenSC based on architecture.
    # The worker image uses the same discovery logic.
    local arch
    arch="$(uname -m)"
    case "$arch" in
        x86_64)
            for candidate in \
                /usr/lib/x86_64-linux-gnu/opensc-pkcs11.so \
                /usr/lib/x86_64-linux-gnu/opensc-pkcs11.so; do
                [[ -f "$candidate" ]] && { echo "$candidate"; return 0; }
            done
            ;;
        aarch64|arm64)
            for candidate in \
                /usr/lib/aarch64-linux-gnu/opensc-pkcs11.so \
                /usr/lib/arm-linux-gnueabihf/opensc-pkcs11.so \
                /usr/lib/opensc-pkcs11.so; do
                [[ -f "$candidate" ]] && { echo "$candidate"; return 0; }
            done
            ;;
    esac
    # Fallback: default container path (worker image ships OpenSC)
    echo "/usr/lib/x86_64-linux-gnu/opensc-pkcs11.so"
}

# --- USB hotplug chain -------------------------------------------------

install_usb_hotplug() {
    local staging_dir="$1"

    info "Installing USB hotplug chain (udev + systemd + helper) ..."

    local helper_dst="/usr/local/libexec/sealforge/pcscd-hotplug-rescan"
    local rule_dst="/etc/udev/rules.d/99-sealforge-token.rules"
    local unit_dst="/etc/systemd/system/sealforge-pcscd-hotplug.service"
    local project_dst="${INSTALL_STATE_DIR}/pcscd-project"

    if dry_run; then
        dim "[DRY-RUN] Would install: $helper_dst, $rule_dst, $unit_dst"
        dim "[DRY-RUN] Would write project name: $PROJECT_NAME"
        dim "[DRY-RUN] Would run: systemctl daemon-reload"
        dim "[DRY-RUN] Would enable: sealforge-pcscd-hotplug.service"
        return 0
    fi

    if [[ "$(id -u)" != "0" ]]; then
        info "USB hotplug chain requires root. sudo will be used."
    fi

    # Use the installer script from the verified staging directory
    local repo_installer="$staging_dir/deploy/scripts/sealforge-hotplug-install.sh"

    if [[ -f "$repo_installer" ]]; then
        run_sudo_cmd bash "$repo_installer" install
    else
        # Fallback: inline install from bundle artifacts
        local helper_src="$staging_dir/deploy/scripts/pcscd-hotplug-rescan"
        local rule_src="$staging_dir/deploy/udev/99-sealforge-token.rules"
        local unit_src="$staging_dir/deploy/systemd/sealforge-pcscd-hotplug.service"

        if [[ ! -f "$helper_src" || ! -f "$rule_src" || ! -f "$unit_src" ]]; then
            err "USB hotplug artifacts not found in release bundle.
  If you cloned the repo locally, run: sudo bash deploy/scripts/sealforge-hotplug-install.sh install"
        fi

        run_sudo_cmd mkdir -p /usr/local/libexec/sealforge "$INSTALL_STATE_DIR"

        # Sourced from verified bundle — safe to install
        run_sudo_cmd cp "$helper_src" "$helper_dst"
        run_sudo_cmd chmod 0750 "$helper_dst"
        run_sudo_cmd cp "$rule_src" "$rule_dst"
        run_sudo_cmd chmod 0644 "$rule_dst"
        run_sudo_cmd cp "$unit_src" "$unit_dst"
        run_sudo_cmd chmod 0644 "$unit_dst"
    fi

    # Write project name — always pinned to PROJECT_NAME
    run_sudo_cmd bash -c "printf '%s\n' '$PROJECT_NAME' > '$project_dst'"
    run_sudo_cmd chmod 0644 "$project_dst"

    run_sudo_cmd udevadm control --reload-rules
    run_sudo_cmd systemctl daemon-reload

    ok "USB hotplug chain installed."
    ok "  Helper: $helper_dst"
    ok "  Rule:   $rule_dst"
    ok "  Unit:   $unit_dst"
    ok "  Project name pinned: $PROJECT_NAME"

    info "The hotplug helper performs a bounded direct pcscd container restart."
    dim "  docker compose restart sealforge-pcscd is intentionally NOT used —"
    dim "  dependency propagation would also restart the signing worker."
}

run_usb_verification() {
    local staging_dir="$1"

    if dry_run; then
        dim "[DRY-RUN] Would run USB token verification smoke test."
        return 0
    fi

    info "Verifying USB token detection ..."

    # Resolve architecture-aware OpenSC path for context (F7 fix)
    local opensc_path
    opensc_path="$(discover_opensc_path)"
    info "Architecture-aware OpenSC candidate: $opensc_path"

    local smoke_script="$staging_dir/tests/ci/smoke-test-usb-token.sh"

    if [[ -f "$smoke_script" ]]; then
        local smoke_rc=0
        local smoke_output
        # Pipe through to capture output while still showing it
        smoke_output="$(bash "$smoke_script" 2>&1)" || smoke_rc=$?
        echo "$smoke_output"

        case $smoke_rc in
            0)
                ok "USB token verification passed."
                ;;
            2)
                # Exit code 2 = no token present (advisory, not fatal — F7 fix)
                warn "USB token verification: no token detected (advisory — not a hardening failure)."
                dim "  No USB token may be attached. Run manually: bash $smoke_script"
                ;;
            1)
                # Exit code 1 = hardening contract violation (FATAL — F7 fix)
                err "USB token verification FAILED — hardening contract violation (exit code 1).
  Check the output above. Run manually: bash $smoke_script"
                ;;
            *)
                # Unknown exit code = unexpected failure
                err "USB token verification FAILED — unexpected exit code $smoke_rc.
  Check the output above. Run manually: bash $smoke_script"
                ;;
        esac
    else
        dim "  smoke-test-usb-token.sh not found in bundle."
        dim "  Clone the repo and run: bash tests/ci/smoke-test-usb-token.sh"
    fi
}

# --- health check (fail-closed) ----------------------------------------

health_check() {
    if dry_run; then
        dim "[DRY-RUN] Would check health endpoints."
        return 0
    fi

    info "Checking health endpoints ..."
    local max_wait=60
    local waited=0
    local interval=3
    local healthy=false

    while (( waited < max_wait )); do
        if curl -kfsS --max-time 5 "https://localhost/health" >/dev/null 2>&1; then
            healthy=true
            break
        fi
        sleep "$interval"
        waited=$(( waited + interval ))
        dim "  Waiting for web to become healthy ... (${waited}s/${max_wait}s)"
    done

    if [[ "$healthy" == "true" ]]; then
        ok "Web health check passed (https://localhost/health)"
    elif [[ "${ALLOW_UNHEALTHY:-false}" == "true" ]]; then
        warn "Web health check timed out after ${max_wait}s (--allow-unhealthy active)."
        dim "  Check logs: docker compose -p $PROJECT_NAME logs sealforge-web"
    else
        err "Web health check FAILED after ${max_wait}s.
  Check logs: docker compose -p $PROJECT_NAME logs sealforge-web
  Use --allow-unhealthy to continue despite health check failure."
    fi
}

# --- existing install detection ----------------------------------------

detect_existing() {
    local staging_dir="$1"
    local has_web=false
    if ! dry_run && docker compose -p "$PROJECT_NAME" ps --format '{{.Service}}' 2>/dev/null | grep -q 'sealforge-web'; then
        has_web=true
    fi
    if [[ "$has_web" == "true" ]]; then
        warn "Existing SealForge containers detected."
        info "Re-running the installer is safe (idempotent). Container state will be reconciled."
        echo ""
    fi

    if [[ -f "$staging_dir/.env" ]]; then
        info ".env already exists at $staging_dir — will not overwrite."
    fi
}

# --- install state persistence -----------------------------------------

persist_install_state() {
    local staging_dir="$1"
    if dry_run; then
        dim "[DRY-RUN] Would persist install state to $INSTALL_STATE_FILE"
        return 0
    fi
    run_sudo_cmd mkdir -p "$INSTALL_STATE_DIR"
    # Write state — contains no secrets but is operationally sensitive.
    # Mode 0640: root:root owned, readable by docker group (F6 fix)
    run_sudo_cmd bash -c "cat > '$INSTALL_STATE_FILE'" <<EOF
# SealForge install state — read by uninstaller
PROJECT_NAME=$PROJECT_NAME
INSTALL_ROOT=$staging_dir
INSTALL_VERSION=${SEALFORGE_VERSION:-unknown}
INSTALL_DATE=$(date -u +%Y-%m-%dT%H:%M:%SZ)
EOF
    run_sudo_cmd chmod 0640 "$INSTALL_STATE_FILE"
    ok "Install state persisted to $INSTALL_STATE_FILE"
}

# --- main --------------------------------------------------------------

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
    umask 077

    if dry_run; then
        dim "Dry-run mode — no changes will be made."
    fi

    # ---- determine staging directory ----
    local staging_dir
    if [[ "${LOCAL_MODE:-false}" == "true" ]]; then
        staging_dir="${LOCAL_PATH:-$(pwd)}"

        # Verify local checkout: must be a git repo, clean, with known commit
        if [[ ! -d "$staging_dir/.git" ]]; then
            err "--local requires a git repository at $staging_dir"
        fi

        # Verify this is a git worktree (supports detached worktrees)
        if ! git -C "$staging_dir" rev-parse --is-inside-work-tree >/dev/null 2>&1; then
            err "--local: $staging_dir is not a valid git working tree."
        fi

        # Check for any uncommitted or untracked changes (F5 fix)
        local dirty
        dirty="$(git -C "$staging_dir" status --porcelain --untracked-files=all 2>/dev/null || true)"
        if [[ -n "$dirty" ]]; then
            err "--local checkout is not clean. The following must be resolved first:

$dirty

  Commit, stash, or remove these changes before using --local."
        fi

        local local_commit
        local_commit="$(git -C "$staging_dir" rev-parse HEAD 2>/dev/null || true)"
        if [[ -z "$local_commit" ]]; then
            err "--local: could not determine HEAD commit."
        fi

        # If SEALFORGE_VERSION is a full commit hash, verify HEAD matches (F5 fix)
        if [[ -n "${SEALFORGE_VERSION:-}" && "${SEALFORGE_VERSION}" =~ ^[0-9a-fA-F]{40}$ ]]; then
            if [[ "$local_commit" != "$SEALFORGE_VERSION" ]]; then
                err "--local: HEAD commit ($local_commit) does not match expected SEALFORGE_VERSION ($SEALFORGE_VERSION).
  Checkout the expected commit or unset SEALFORGE_VERSION."
            fi
        fi

        ok "Local checkout mode — commit: ${local_commit:0:12}"
        dim "  Directory: $staging_dir"
    else
        # Bundle mode: download into secure staging directory
        staging_dir="$(mktemp -d /tmp/sealforge-install.XXXXXX)"
        trap 'rm -rf "$staging_dir"' EXIT
        download_bundle "$staging_dir"
    fi

    # ---- detect existing ----
    detect_existing "$staging_dir"

    # ---- .env ----
    setup_env_file "$staging_dir"

    # ---- USB token support ----
    local usb_enabled=false
    if [[ "${NO_USB:-false}" == "true" ]]; then
        info "USB token support disabled (--no-usb)."
    elif [[ "${YES_MODE:-false}" == "true" ]]; then
        info "Non-interactive mode — USB token support disabled by default."
        dim "  Use --no-usb to be explicit; remove --yes for interactive prompts."
    else
        echo ""
        # Ensure we have a TTY for interactive prompt
        if [[ ! -t 0 ]] && [[ -e /dev/tty ]]; then
            exec </dev/tty
        fi
        read -r -p "  Enable USB token hotplug support? [y/N]: " usb_choice
        case "$usb_choice" in
            [yY]|[yY][eE][sS]) usb_enabled=true ;;
            *) usb_enabled=false
               info "USB token support skipped — base compose only." ;;
        esac
    fi

    # ---- env-based token config ----
    prompt_env_config "$staging_dir"

    # ---- docker compose up ----
    echo ""
    info "Starting SealForge via Docker Compose ..."

    local compose_files=("-f" "$staging_dir/docker-compose.yml")
    if [[ "$usb_enabled" == "true" ]]; then
        compose_files+=("-f" "$staging_dir/docker-compose.usb.yml")
    fi

    if dry_run; then
        dim "[DRY-RUN] docker compose --project-directory $staging_dir -p $PROJECT_NAME ${compose_files[*]} up -d --build"
    else
        docker compose --project-directory "$staging_dir" -p "$PROJECT_NAME" "${compose_files[@]}" up -d --build
        ok "Docker Compose started."
    fi

    # ---- USB hotplug chain (if USB enabled) ----
    if [[ "$usb_enabled" == "true" ]]; then
        echo ""
        install_usb_hotplug "$staging_dir"
        if ! dry_run; then
            sleep 10
        fi
        run_usb_verification "$staging_dir"
    fi

    # ---- persist install state ----
    echo ""
    persist_install_state "$staging_dir"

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
    echo "  │    docker compose -p $PROJECT_NAME logs sealforge-web \\"
    echo "  │      | grep 'setup code'                         │"
    echo "  │                                                  │"
    echo "  │  Uninstall:                                      │"
    echo "  │    bash uninstall.sh                             │"
    if [[ "$usb_enabled" == "true" ]]; then
    echo "  │                                                  │"
    echo "  │  USB token smoke test:                          │"
    echo "  │    bash tests/ci/smoke-test-usb-token.sh         │"
    fi
    echo "  └──────────────────────────────────────────────────┘"
    echo ""

    # Keep staging dir if local mode (don't let trap remove it)
    if [[ "${LOCAL_MODE:-false}" != "true" ]]; then
        trap - EXIT
    fi
}

# --- arg parsing -------------------------------------------------------

DRY_RUN=false
YES_MODE=false
NO_USB=false
LOCAL_MODE=false
LOCAL_PATH=""
ALLOW_UNHEALTHY=false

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
        --local)
            LOCAL_MODE=true
            shift
            if [[ $# -gt 0 && "$1" != -* ]]; then
                LOCAL_PATH="$1"
                shift
            fi
            ;;
        --allow-unhealthy)
            ALLOW_UNHEALTHY=true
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
