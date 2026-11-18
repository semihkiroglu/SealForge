#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

# SealForge installer — verified-bundle deployment
#
# LOW tier (SHA-256 manifest): version-pinned release assets and a complete
# tarball whose every regular file is listed in the signed manifest.
#
# MEDIUM tier: the release manifest is always downloaded and verified with the
# embedded minisign public key before the tarball is trusted.
#
# Usage:
#   curl -fsSL -o install.sh <release-asset-url>
#   bash install.sh
#   SEALFORGE_VERSION=<release-tag> bash install.sh    # pin a specific release
#   bash install.sh --local PATH --expected-commit <full-sha>

readonly PROJECT_NAME="sealforge"
readonly INSTALL_STATE_DIR="${SEALFORGE_INSTALL_STATE_DIR:-/etc/sealforge}"
readonly INSTALL_STATE_FILE="${SEALFORGE_INSTALL_STATE_FILE:-${INSTALL_STATE_DIR}/install-state}"
readonly RELEASE_REPOSITORY="${SEALFORGE_RELEASE_REPOSITORY:-SealForgeProject/sealforge}"
readonly RELEASE_ROOT_BASE="${SEALFORGE_RELEASE_ROOT:-/opt/sealforge/releases}"
readonly EMBEDDED_MINISIGN_PUBLIC_KEY=$(cat <<'EOF'
untrusted comment: minisign public key 798A648B09F9257A
RWR6JfkJi2SKeRfLcJtLDybZVePnHHRwqvgEVbYECkWESiDHucnp+jBK
EOF
)

RELEASE_BUNDLE_MODE=false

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
  bash install.sh
  SEALFORGE_VERSION=<release-tag> bash install.sh    # pin a specific release
  bash install.sh --local PATH --expected-commit <full-sha>

Options:
  --dry-run         Print what would happen without making changes.
  --yes             Accept all defaults non-interactively (no USB, no env prompts).
  --no-usb          Skip USB token hotplug chain even in interactive mode.
  --local [PATH]    Use a clean local checkout at PATH (development only).
  --expected-commit Full 40-character commit SHA required with --local.
  --allow-unhealthy Continue even if health check fails (default: fail-closed).
  --help, -h        Show this help.

Bundle mode downloads install-manifest.sha256, its minisign signature, and the
complete release tarball from the GitHub Release assets (latest release by
default; pin with SEALFORGE_VERSION). The manifest is verified with the
embedded minisign public key before the tarball is downloaded; the verified
bundle is promoted to $RELEASE_ROOT_BASE/<artifact-sha256>. No files from the
current working directory are trusted in bundle mode.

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

# VERIFY_SIGNATURE is kept as a small primitive so CI can exercise its
# fail-closed behavior independently. Production always calls it through
# verify_manifest_signature(), which writes the embedded public key and never
# permits an unsigned release manifest.
VERIFY_SIGNATURE() {
    local manifest_file="$1"
    local public_key="${2:-${SEALFORGE_PUBKEY:-}}"

    # A bare primitive call without a key is a no-op for unit-level callers.
    # The production wrapper below always supplies the embedded key.
    [[ -n "$public_key" ]] || return 0

    command -v minisign >/dev/null 2>&1 || err "minisign is required for release-manifest verification."
    [[ -f "$public_key" ]] || err "Manifest public key file not found: $public_key"

    local sig_file="${manifest_file}.minisig"
    [[ -f "$sig_file" ]] || err "Manifest signature file not found: $sig_file"

    minisign -V -q -x "$sig_file" -p "$public_key" -m "$manifest_file" \
        || err "Manifest signature verification FAILED — the manifest may have been tampered with."
}

# Verify the signed manifest BEFORE downloading the release tarball.
verify_manifest_signature() {
    local manifest_file="$1"
    local key_file
    key_file="$(dirname "$manifest_file")/.sealforge-release.pub"

    umask 077
    printf '%s\n' "$EMBEDDED_MINISIGN_PUBLIC_KEY" > "$key_file"
    chmod 0644 "$key_file"
    VERIFY_SIGNATURE "$manifest_file" "$key_file"
    rm -f "$key_file"
    ok "Manifest signature verified with the embedded release key."
}

manifest_entry_digest() {
    local manifest_file="$1"
    local wanted_path="$2"
    local line digest filepath entry_mode entry_type
    local found=false

    while IFS= read -r line || [[ -n "$line" ]]; do
        [[ -z "$line" || "$line" == \#* ]] && continue
        [[ "$line" =~ ^([0-9a-f]{64})\ \ ([0-7]{4})\ \ ([fda])\ \ ([A-Za-z0-9._/-]+)$ ]] || continue
        digest="${BASH_REMATCH[1]}"
        entry_mode="${BASH_REMATCH[2]}"
        entry_type="${BASH_REMATCH[3]}"
        filepath="${BASH_REMATCH[4]}"
        filepath="${filepath#./}"
        if [[ "$filepath" == "$wanted_path" ]]; then
            [[ "$found" == false ]] || err "Manifest contains duplicate entry: $wanted_path"
            printf '%s\n' "$digest"
            found=true
        fi
    done < "$manifest_file"

    [[ "$found" == true ]] || return 1
}

# Compute the release digest from the canonical path/content/type/mode set.
# The signed manifest binds the exact metadata the installer will apply after
# extraction; gzip and tar container bytes may vary between builders.
canonical_release_digest() {
    local manifest_file="$1"
    local tarball_file="$2"
    local tarball_name
    tarball_name="${3:-$(basename "$tarball_file")}"

    python3 - "$manifest_file" "$tarball_file" "$tarball_name" <<'PY'
import hashlib
import posixpath
import re
import sys
import tarfile

manifest_path, tarball_path, tarball_name = sys.argv[1:]
entry_re = re.compile(r"^([0-9a-f]{64})  ([0-7]{4})  ([fda])  ([A-Za-z0-9._/-]+)$")
manifest_entries = {}
tarball_digest = None
empty_digest = hashlib.sha256(b"").hexdigest()

with open(manifest_path, encoding="utf-8") as handle:
    for raw in handle:
        line = raw.rstrip("\n")
        if not line.strip() or line.startswith("#"):
            continue
        match = entry_re.fullmatch(line)
        if match is None:
            raise SystemExit(f"invalid canonical manifest entry: {line}")
        digest, mode, member_type, path = match.groups()
        if path in manifest_entries or (member_type == "a" and tarball_digest is not None):
            raise SystemExit(f"duplicate manifest entry: {path}")
        if (path.startswith("/") or path in {".", ".."}
                or path.startswith("./") or path.startswith("../")
                or "/../" in path or path.endswith("/..")
                or "/./" in path or path.endswith("/.")
                or "//" in path or path.endswith("/")):
            raise SystemExit(f"unsafe manifest path: {path}")
        if member_type == "a":
            if path != tarball_name:
                raise SystemExit(f"manifest archive entry does not match downloaded tarball: {path}")
            tarball_digest = digest
        else:
            manifest_entries[path] = (digest, mode, member_type)

if tarball_digest is None:
    raise SystemExit(f"signed manifest does not contain the release tarball: {tarball_name}")
if not manifest_entries:
    raise SystemExit("signed manifest contains no release entries")


def canonical_digest(entries):
    result = hashlib.sha256()
    for path in sorted(entries):
        digest, mode, member_type = entries[path]
        result.update(path.encode("utf-8"))
        result.update(b"\0")
        result.update(member_type.encode("ascii"))
        result.update(b"\0")
        result.update(mode.encode("ascii"))
        result.update(b"\0")
        result.update(digest.encode("ascii"))
        result.update(b"\n")
    return result.hexdigest()

manifest_content_digest = canonical_digest(manifest_entries)
if tarball_digest != manifest_content_digest:
    raise SystemExit(
        "signed manifest tarball digest does not match its canonical content/type/mode set"
    )

actual_entries = {}
with tarfile.open(tarball_path, mode="r:gz") as archive:
    for member in archive.getmembers():
        raw_name = member.name
        if member.isdir():
            name = raw_name.rstrip("/")
            if raw_name not in {name, name + "/"}:
                raise SystemExit(f"unsafe release tar directory path: {raw_name!r}")
            member_type = "d"
            digest = empty_digest
        elif member.isfile():
            name = raw_name
            if name.endswith("/"):
                raise SystemExit(f"unsafe release tar file path: {raw_name!r}")
            member_type = "f"
            handle = archive.extractfile(member)
            if handle is None:
                raise SystemExit(f"release tar member has no content: {name}")
            digest = hashlib.sha256(handle.read()).hexdigest()
        else:
            raise SystemExit(f"release tar contains a non-regular member: {raw_name}")

        normalized = posixpath.normpath(name)
        if (not name or name.startswith("/") or normalized in ("", ".", "..")
                or normalized.startswith("../") or "\x00" in name
                or "\\" in name or normalized != name):
            raise SystemExit(f"unsafe release tar path: {raw_name!r}")
        if normalized in actual_entries:
            raise SystemExit(f"duplicate release tar member: {normalized}")
        actual_entries[normalized] = (
            digest,
            f"{member.mode & 0o7777:04o}",
            member_type,
        )

missing = sorted(set(manifest_entries) - set(actual_entries))
extra = sorted(set(actual_entries) - set(manifest_entries))
if missing or extra:
    if missing:
        print("manifest files missing from tarball: " + ", ".join(missing), file=sys.stderr)
    if extra:
        print("tarball files absent from signed manifest: " + ", ".join(extra), file=sys.stderr)
    raise SystemExit(1)

actual_content_digest = canonical_digest(actual_entries)
if actual_content_digest != tarball_digest:
    raise SystemExit(
        "release tarball content/type/mode digest does not match the signed manifest"
    )
print(actual_content_digest)
PY
}

validate_release_tarball() {
    local manifest_file="$1"
    local tarball_file="$2"
    local tarball_name
    tarball_name="$(basename "$tarball_file")"

    canonical_release_digest "$manifest_file" "$tarball_file" "$tarball_name" >/dev/null
}

verify_manifest() {
    local manifest_file="$1"
    local staging_dir="$2"
    local line digest filepath entry_mode entry_type target actual
    local failures=0
    local entries=0
    local manifest_input="$manifest_file"
    local manifest_tmp=""
    declare -A seen_paths=()

    info "Verifying bundle integrity (canonical SHA-256 manifest) ..."
    if (( EUID == 0 )); then
        [[ -f "$manifest_file" && ! -L "$manifest_file" ]] \
            || err "Manifest file not found or symlinked: $manifest_file"
    else
        if ! sudo test -f "$manifest_file" || ! sudo test ! -L "$manifest_file"; then
            err "Manifest file not found or symlinked: $manifest_file"
        fi
        if [[ ! -r "$manifest_file" ]]; then
            manifest_tmp="$(mktemp)"
            sudo cat -- "$manifest_file" | tee "$manifest_tmp" >/dev/null \
                || err "Could not read protected manifest: $manifest_file"
            manifest_input="$manifest_tmp"
        fi
    fi

    while IFS= read -r line || [[ -n "$line" ]]; do
        [[ -z "$line" || "$line" == \#* ]] && continue
        if [[ ! "$line" =~ ^([0-9a-f]{64})\ \ ([0-7]{4})\ \ ([fda])\ \ ([A-Za-z0-9._/-]+)$ ]]; then
            err "Invalid canonical manifest line (expected digest, mode, type, path): $line"
        fi

        digest="${BASH_REMATCH[1]}"
        entry_mode="${BASH_REMATCH[2]}"
        entry_type="${BASH_REMATCH[3]}"
        filepath="${BASH_REMATCH[4]}"
        case "$filepath" in
            /*|.|..|./*|../*|*/../*|*/..|*'/./'*|*/.|*//*/|*//*|*/)
                err "Unsafe manifest path rejected: $filepath"
                ;;
        esac
        [[ -z "${seen_paths[$filepath]+x}" ]] || err "Duplicate manifest path rejected: $filepath"
        seen_paths["$filepath"]=$digest
        entries=$((entries + 1))

        if [[ "$entry_type" == "a" ]]; then
            [[ "$filepath" == sealforge-*.tar.gz ]] \
                || err "Invalid archive entry in signed manifest: $filepath"
            continue
        fi

        target="$staging_dir/$filepath"
        case "$entry_type" in
            d)
                if ! persistent_test -d "$target" || persistent_test -L "$target"; then
                    warn "Manifest directory not found in bundle: $filepath"
                    failures=$((failures + 1))
                fi
                ;;
            f)
                if ! persistent_test -f "$target" || persistent_test -L "$target"; then
                    warn "Manifest file not found in bundle: $filepath"
                    failures=$((failures + 1))
                    continue
                fi
                if (( EUID == 0 )); then
                    actual="$(sha256sum -- "$target" | awk '{print $1}')"
                else
                    actual="$(sudo sha256sum -- "$target" | awk '{print $1}')"
                fi
                if [[ "$actual" != "$digest" ]]; then
                    warn "Digest mismatch: $filepath"
                    dim "  expected: $digest"
                    dim "  actual:   $actual"
                    failures=$((failures + 1))
                fi
                ;;
            *)
                err "Unsupported manifest entry type: $entry_type ($filepath)"
                ;;
        esac
    done < "$manifest_input"

    [[ -z "$manifest_tmp" ]] || rm -f -- "$manifest_tmp"
    (( entries > 0 )) || err "Manifest contains no artifact entries."
    (( failures == 0 )) || err "Bundle verification FAILED — $failures file(s) did not match the manifest."
    ok "All $entries canonical manifest entries verified against the release bundle."
}

# Release modes are a signed policy, not inherited from the caller's umask or
# tar implementation. Directories are traversable by the docker group, normal
# files are group-readable, and only shell entrypoints receive execute bits.
normalize_release_modes() {
    local root="$1"
    local group_id=0

    if dry_run; then
        dim "[DRY-RUN] Would normalize signed release modes under $root"
        return 0
    fi
    if getent group docker >/dev/null 2>&1; then
        group_id="$(getent group docker | cut -d: -f3)"
    fi

    run_sudo_cmd python3 - "$root" "$group_id" <<'PY'
import os
import stat
import sys
from pathlib import Path

root = Path(sys.argv[1])
group_id = int(sys.argv[2])
if root.is_symlink() or not root.is_dir():
    raise SystemExit(f"release root is not a real directory: {root}")


def expected_mode(relative: str, is_directory: bool) -> int:
    if is_directory:
        return 0o750
    if relative in {"install.sh", "uninstall.sh"} or relative.endswith(".sh"):
        return 0o750
    return 0o640

for current, directories, files in os.walk(root, topdown=True, followlinks=False):
    current_path = Path(current)
    for name in list(directories) + list(files):
        path = current_path / name
        relative = path.relative_to(root).as_posix()
        metadata = os.lstat(path)
        if stat.S_ISLNK(metadata.st_mode):
            raise SystemExit(f"release tree contains a symlink: {relative}")
        is_directory = stat.S_ISDIR(metadata.st_mode)
        if not is_directory and not stat.S_ISREG(metadata.st_mode):
            raise SystemExit(f"release tree contains an unsupported type: {relative}")
        os.chown(path, 0, group_id)
        os.chmod(path, expected_mode(relative, is_directory))

os.chown(root, 0, group_id)
os.chmod(root, 0o750)
PY
}

# Verify the normalized modes and the complete path allowlist after promotion.
# The allowlist comes from the signed canonical manifest; only the mutable .env
# and the manifest itself may exist outside its entries.
verify_release_mode_contract() {
    local root="$1"
    local manifest="$root/install-manifest.sha256"

    [[ -f "$manifest" ]] || return 0
    run_sudo_cmd python3 - "$root" "$manifest" <<'PY'
import os
import re
import stat
import sys
from pathlib import Path

root, manifest = map(Path, sys.argv[1:])
entry_re = re.compile(r"^([0-9a-f]{64})  ([0-7]{4})  ([fda])  ([A-Za-z0-9._/-]+)$")
entries = {}
with manifest.open(encoding="utf-8") as handle:
    for raw in handle:
        line = raw.rstrip("\n")
        if not line.strip() or line.startswith("#"):
            continue
        match = entry_re.fullmatch(line)
        if match is None:
            raise SystemExit(f"invalid canonical manifest entry: {line}")
        _, mode, member_type, relative = match.groups()
        if member_type == "a":
            continue
        if relative in entries:
            raise SystemExit(f"duplicate canonical manifest path: {relative}")
        entries[relative] = (member_type, int(mode, 8))

for relative, (member_type, expected_mode) in entries.items():
    path = root / relative
    try:
        metadata = os.lstat(path)
    except FileNotFoundError as exc:
        raise SystemExit(f"manifest path is missing after promotion: {relative}") from exc
    if stat.S_ISLNK(metadata.st_mode):
        raise SystemExit(f"manifest path is symlinked after promotion: {relative}")
    if member_type == "d" and not stat.S_ISDIR(metadata.st_mode):
        raise SystemExit(f"manifest directory changed type: {relative}")
    if member_type == "f" and not stat.S_ISREG(metadata.st_mode):
        raise SystemExit(f"manifest file changed type: {relative}")
    actual_mode = stat.S_IMODE(metadata.st_mode)
    if actual_mode != expected_mode:
        raise SystemExit(
            f"release mode mismatch for {relative}: expected {expected_mode:04o}, got {actual_mode:04o}"
        )
    policy_mode = 0o750 if member_type == "d" or relative.endswith(".sh") else 0o640
    if actual_mode != policy_mode:
        raise SystemExit(f"manifest mode is outside the release allowlist: {relative}")

for current, directories, files in os.walk(root, topdown=True, followlinks=False):
    current_path = Path(current)
    for name in list(directories) + list(files):
        path = current_path / name
        relative = path.relative_to(root).as_posix()
        if relative in entries or relative in {".env", "install-manifest.sha256"}:
            continue
        raise SystemExit(f"unlisted path in promoted release root: {relative}")
PY
}

# --- bundle download ---------------------------------------------------

# Download a GitHub Release asset. Public releases are fetched directly from
# the asset URL. The version may be "latest" (default) or a pinned semantic
# version via SEALFORGE_VERSION. No token is ever required.
download_release_asset() {
    local version="$1"
    local asset_name="$2"
    local destination="$3"
    local direct_url
    if [[ "$version" == "latest" ]]; then
        direct_url="https://github.com/${RELEASE_REPOSITORY}/releases/latest/download/${asset_name}"
    else
        direct_url="https://github.com/${RELEASE_REPOSITORY}/releases/download/${version}/${asset_name}"
    fi

    curl -fsSL --retry 2 --max-time 300 \
        -o "$destination" "$direct_url" \
        || err "Failed to download release asset: $asset_name"
}

download_bundle() {
    local staging_dir="$1"
    local version="${SEALFORGE_VERSION:-latest}"
    local manifest_file="$staging_dir/install-manifest.sha256"
    local tarball_name tarball_file expected_hash actual_hash

    if [[ "$version" != "latest" ]]; then
        [[ "$version" =~ ^v[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]] \
            || err "Bundle release version is not a pinned semantic version: $version"
        tarball_name="sealforge-${version}.tar.gz"
    fi
    RELEASE_BUNDLE_MODE=true
    info "Downloading SealForge release bundle (version: $version) ..."

    info "Downloading signed release manifest ..."
    download_release_asset "$version" "install-manifest.sha256" "$manifest_file"
    download_release_asset "$version" "install-manifest.sha256.minisig" "${manifest_file}.minisig"
    verify_manifest_signature "$manifest_file"

    if [[ "$version" == "latest" ]]; then
        tarball_name="$(awk '$3 == "a" && $4 ~ /^sealforge-.*\.tar\.gz$/ { print $4; exit }' "$manifest_file")"
        [[ -n "$tarball_name" ]] || err "Release tarball name not found in the signed manifest."
        RELEASE_VERSION_RESOLVED="${tarball_name#sealforge-}"
        RELEASE_VERSION_RESOLVED="${RELEASE_VERSION_RESOLVED%.tar.gz}"
    else
        RELEASE_VERSION_RESOLVED="$version"
    fi
    local tarball_file="$staging_dir/${tarball_name}"

    info "Downloading release tarball: $tarball_name ..."
    download_release_asset "$version" "$tarball_name" "$tarball_file"

    expected_hash="$(manifest_entry_digest "$manifest_file" "$tarball_name" || true)"
    [[ "$expected_hash" =~ ^[0-9a-f]{64}$ ]] || err "Canonical release digest not found in the signed manifest for $tarball_name"

    actual_hash="$(canonical_release_digest "$manifest_file" "$tarball_file" "$tarball_name")" \
        || err "Release tarball content validation failed."
    [[ "$actual_hash" == "$expected_hash" ]] || err "Release content digest mismatch:\n  expected: $expected_hash\n  actual:   $actual_hash\n  The release tarball content may have been tampered with or corrupted."
    ok "Canonical release content verified: ${actual_hash:0:16}..."
    BUNDLE_ARTIFACT_SHA256="$actual_hash"

    validate_release_tarball "$manifest_file" "$tarball_file"
    info "Extracting release tarball ..."
    tar --no-same-owner --no-same-permissions -xzf "$tarball_file" -C "$staging_dir" \
        || err "Failed to extract release tarball."
    verify_manifest "$manifest_file" "$staging_dir"
    rm -f -- "$tarball_file" "${manifest_file}.minisig"
    normalize_release_modes "$staging_dir"
    verify_release_mode_contract "$staging_dir"
    ok "Bundle downloaded, verified, and mode-normalized in $staging_dir"
}


# Redirect stdin to the controlling terminal without relying on `[[ -t
# /dev/tty ]]`, which tests a numeric file descriptor and is always false for
# a device path. The caller decides whether failure is advisory or fatal.
redirect_stdin_to_tty() {
    [[ -r /dev/tty ]] || return 1
    exec </dev/tty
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

# Persistent release roots are intentionally root-owned and may not be
# traversable by the invoking operator until the docker group ACL is applied.
# Use a privileged read-only probe for those paths; never weaken the ownership
# or mode checks merely to make them visible to the caller.
persistent_test() {
    if (( EUID == 0 )); then
        test "$@"
    else
        sudo test "$@"
    fi
}

persistent_stat() {
    if (( EUID == 0 )); then
        stat "$@"
    else
        sudo stat "$@"
    fi
}

# Verify a regular release file before it becomes an input to sudo.
verify_persistent_file() {
    local file="$1"
    local label="$2"
    local owner mode

    if ! persistent_test -f "$file"; then
        err "$label is missing, not regular, or is a symlink: $file"
    fi
    if persistent_test -L "$file"; then
        err "$label is missing, not regular, or is a symlink: $file"
    fi
    owner="$(persistent_stat -c '%u:%g' "$file" 2>/dev/null || true)"
    mode="$(persistent_stat -c '%a' "$file" 2>/dev/null || true)"
    [[ "${owner%%:*}" == "0" ]] || err "$label is not root-owned: $file (owner=$owner)"
    [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read mode for $label: $file"
    (( (8#$mode & 0022) == 0 )) || err "$label is writable by group or other: $file (mode=$mode)"
}

# The deployment root is deliberately outside /tmp and below a root-owned,
# non-writable release directory. Every parent is checked to stop symlink/path
# substitution before any privileged helper is executed.
verify_persistent_release_root() {
    local root="$1"
    local current="$root"
    local owner mode

    [[ "$root" == "$RELEASE_ROOT_BASE"/* ]] || err "Install root is outside the configured release root: $root"
    [[ "$root" != /tmp/* && "$root" != /var/tmp/* ]] || err "Install root must never be under a temporary directory: $root"
    if persistent_test -L "$root" || ! persistent_test -d "$root"; then
        err "Install root is missing or symlinked: $root"
    fi

    while :; do
        if persistent_test -L "$current" || ! persistent_test -d "$current"; then
            err "Install root path chain is missing or symlinked: $current"
        fi
        owner="$(persistent_stat -c '%u:%g' "$current" 2>/dev/null || true)"
        mode="$(persistent_stat -c '%a' "$current" 2>/dev/null || true)"
        [[ "${owner%%:*}" == "0" ]] || err "Install root path is not root-owned: $current (owner=$owner)"
        [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read install-root mode: $current"
        (( (8#$mode & 0022) == 0 )) || err "Install root path is writable by group or other: $current (mode=$mode)"
        [[ "$current" == / ]] && break
        current="${current%/*}"
        [[ -n "$current" ]] || current=/
    done

    verify_persistent_file "$root/docker-compose.yml" "release Compose file"
}

# Re-check every immutable file listed by the signed bundle manifest before an
# existing artifact root is reused. `.env` is intentionally not in that
# manifest: it is mutable deployment configuration handled transactionally by
# sync_deployment_env().
verify_persistent_release_integrity() {
    local root="$1"
    local manifest="$root/install-manifest.sha256"

    verify_persistent_release_root "$root"
    if persistent_test -f "$manifest"; then
        verify_persistent_file "$manifest" "release manifest"
        verify_manifest "$manifest" "$root"
    else
        info "No signed bundle manifest in $root; immutable local checkout checks remain active."
    fi
}

# Ensure the deployment .env exists in the persistent release root. An
# existing operator .env is never edited: token module/certificate selection
# and the timestamp URL are Admin UI runtime settings stored in PostgreSQL,
# not installer-managed environment keys.
sync_deployment_env() {
    local source_env="$1"
    local target_root="$2"
    local target_env="$target_root/.env"

    [[ -f "$source_env" ]] || return 0
    if ! persistent_test -e "$target_env"; then
        local new_mode=0600
        local new_group=0
        local new_tmp="$target_root/.env.sync.$$"
        run_sudo_cmd install -o 0 -g "$new_group" -m "$new_mode" "$source_env" "$new_tmp"
        run_sudo_cmd mv -f -- "$new_tmp" "$target_env"
    fi

    verify_persistent_file "$target_env" "deployment .env"
}

verify_persistent_parent_chain() {
    local path="$1"
    local current="$path"
    local owner mode

    [[ "$path" == /* ]] || err "Release-root parent must be an absolute path: $path"
    [[ "$path" != /tmp/* && "$path" != /var/tmp/* ]] || err "Release-root parent must never be temporary: $path"
    persistent_test ! -L "$path" || err "Release-root parent is symlinked: $path"

    while ! persistent_test -e "$current"; do
        [[ "$current" != / ]] || break
        current="${current%/*}"
        [[ -n "$current" ]] || current=/
    done
    while :; do
        if persistent_test -L "$current" || ! persistent_test -d "$current"; then
            err "Release-root parent is missing or symlinked: $current"
        fi
        owner="$(persistent_stat -c '%u:%g' "$current" 2>/dev/null || true)"
        mode="$(persistent_stat -c '%a' "$current" 2>/dev/null || true)"
        [[ "${owner%%:*}" == "0" ]] || err "Release-root parent is not root-owned: $current (owner=$owner)"
        [[ "$mode" =~ ^[0-7]+$ ]] || err "Could not read release-root parent mode: $current"
        (( (8#$mode & 0022) == 0 )) || err "Release-root parent is writable by group or other: $current (mode=$mode)"
        [[ "$current" == / ]] && break
        current="${current%/*}"
        [[ -n "$current" ]] || current=/
    done
}

# Create every missing release-root component separately. A single `install -d`
# on a deep path applies its mode only to the leaf and leaves intermediate
# parents at the caller's umask-derived 0755. Each new component is therefore
# explicitly root-owned and non-world-traversable before the final chain check.
create_persistent_parent_chain() {
    local path="$1"
    local current="$path"
    local index
    local parent_group=0
    local -a missing=()

    [[ "$path" == /* && "$path" != / ]] || err "Release-root parent must be an absolute non-root path: $path"
    [[ "$path" != /tmp/* && "$path" != /var/tmp/* ]] || err "Release-root parent must never be temporary: $path"
    persistent_test ! -L "$path" || err "Release-root parent is symlinked: $path"

    if getent group docker >/dev/null 2>&1; then
        parent_group=docker
    fi

    while ! persistent_test -e "$current"; do
        missing+=("$current")
        [[ "$current" != / ]] || err "Release-root parent chain cannot reach an existing root: $path"
        current="${current%/*}"
        [[ -n "$current" ]] || current=/
    done

    verify_persistent_parent_chain "$current"
    for ((index=${#missing[@]} - 1; index >= 0; index--)); do
        run_sudo_cmd install -d -o 0 -g "$parent_group" -m 0750 "${missing[index]}"
    done
    verify_persistent_parent_chain "$path"
}

promote_to_persistent_root() {
    local source_dir="$1"
    local artifact_sha256="$2"
    local target

    [[ "$artifact_sha256" =~ ^[0-9a-f]{64}$ ]] || err "Invalid release artifact digest: $artifact_sha256"
    [[ "$RELEASE_ROOT_BASE" != /tmp/* && "$RELEASE_ROOT_BASE" != /var/tmp/* ]] \
        || err "SEALFORGE_RELEASE_ROOT cannot be a temporary directory."

    if dry_run; then
        DEPLOYMENT_ROOT="$source_dir"
        dim "[DRY-RUN] Would promote verified bundle to $RELEASE_ROOT_BASE/$artifact_sha256"
        return 0
    fi

    create_persistent_parent_chain "$RELEASE_ROOT_BASE"
    if getent group docker >/dev/null 2>&1; then
        run_sudo_cmd chgrp docker "$RELEASE_ROOT_BASE"
        run_sudo_cmd chmod 0750 "$RELEASE_ROOT_BASE"
    fi
    target="$RELEASE_ROOT_BASE/$artifact_sha256"
    if ! persistent_test -e "$target"; then
        persistent_test ! -L "$target" || err "Refusing symlinked release target: $target"
        run_sudo_cmd install -d -o 0 -g 0 -m 0750 "$target"
        run_sudo_cmd cp -a "$source_dir/." "$target/"
        run_sudo_cmd chown -R 0:0 "$target"
    else
        if ! persistent_test -d "$target" || persistent_test -L "$target"; then
            err "Existing release target is not a regular directory: $target"
        fi
        verify_persistent_release_integrity "$target"
    fi

    # `.env` is mutable operator configuration. The installer never edits an
    # existing deployment .env; a missing one is restored from the verified
    # staging copy under the root-only permission contract.
    sync_deployment_env "$source_dir/.env" "$target"
    normalize_release_modes "$target"
    if [[ "$RELEASE_BUNDLE_MODE" == "true" ]]; then
        verify_release_mode_contract "$target"
    fi

    verify_persistent_release_integrity "$target"
    DEPLOYMENT_ROOT="$target"
    ARTIFACT_SHA256="$artifact_sha256"
    ok "Verified bundle promoted to immutable release root: $target"
}

# --- openSC path discovery ---------------------------------------------

discover_opensc_path() {
    local verified_bundle_root="$1"
    local resolver="$verified_bundle_root/deploy/scripts/resolve-opensc-module.sh"
    [[ -n "$verified_bundle_root" && -d "$verified_bundle_root" && ! -L "$verified_bundle_root" ]] \
        || err "Verified bundle root is missing or symlinked."
    [[ -r "$resolver" && ! -L "$resolver" ]] || err "Shared OpenSC resolver is missing from the verified bundle."
    # shellcheck source=/dev/null
    source "$resolver"
    SEALFORGE_ALLOW_MISSING_OPENSC_MODULE=true resolve_opensc_module \
        || err "Unsupported architecture for OpenSC module resolution."
}

# Calculate and validate the digests that the uninstaller needs before any
# privileged USB side effect. Persisting these values first makes a later
# compose/hotplug/smoke failure safely recoverable.
prepare_hotplug_metadata() {
    local staging_dir="$1"
    local repo_installer="$staging_dir/deploy/scripts/sealforge-hotplug-install.sh"
    local helper_source="$staging_dir/deploy/scripts/pcscd-hotplug-rescan"

    verify_persistent_release_root "$staging_dir"
    verify_persistent_file "$repo_installer" "release helper installer"
    verify_persistent_file "$helper_source" "release hotplug helper"
    HOTPLUG_HELPER_SHA256="$(sha256sum "$helper_source" | awk '{print $1}')"
    HOTPLUG_INSTALLER_SHA256="$(sha256sum "$repo_installer" | awk '{print $1}')"
    if [[ -f "$staging_dir/install-manifest.sha256" ]]; then
        local expected_helper_digest expected_installer_digest
        expected_helper_digest="$(manifest_entry_digest "$staging_dir/install-manifest.sha256" "deploy/scripts/pcscd-hotplug-rescan" || true)"
        expected_installer_digest="$(manifest_entry_digest "$staging_dir/install-manifest.sha256" "deploy/scripts/sealforge-hotplug-install.sh" || true)"
        [[ "$HOTPLUG_HELPER_SHA256" == "$expected_helper_digest" ]] \
            || err "Verified release hotplug helper digest does not match the signed manifest."
        [[ "$HOTPLUG_INSTALLER_SHA256" == "$expected_installer_digest" ]] \
            || err "Verified release hotplug installer digest does not match the signed manifest."
    fi
}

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

    # Only execute the helper installer from the immutable, root-owned release
    # root. The helper installer repeats source ownership checks before copying
    # anything into a privileged host path.
    prepare_hotplug_metadata "$staging_dir"
    local repo_installer="$staging_dir/deploy/scripts/sealforge-hotplug-install.sh"
    run_sudo_cmd bash "$repo_installer" install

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

    # Resolve architecture-aware OpenSC path from the verified deployment root,
    # never from the standalone bootstrap script directory.
    local opensc_path
    opensc_path="$(discover_opensc_path "$staging_dir")"
    info "Architecture-aware OpenSC candidate: $opensc_path"

    local smoke_script="$staging_dir/tests/ci/smoke-test-usb-token.sh"

    if [[ -f "$smoke_script" ]]; then
        local smoke_rc=0
        local smoke_output
        # Pass the architecture-resolved path explicitly so the smoke test
        # cannot silently fall back to an amd64 path on arm64.
        smoke_output="$(SEALFORGE_OPENSC_MODULE_PATH="$opensc_path" bash "$smoke_script" 2>&1)" || smoke_rc=$?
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
    local deployment_root="$1"
    local usb_enabled="$2"
    local helper_digest="${HOTPLUG_HELPER_SHA256:-none}"
    local installer_digest="${HOTPLUG_INSTALLER_SHA256:-none}"

    [[ "$helper_digest" == "none" || "$helper_digest" =~ ^[0-9a-f]{64}$ ]] \
        || err "Invalid hotplug helper digest in install state: $helper_digest"
    [[ "$installer_digest" == "none" || "$installer_digest" =~ ^[0-9a-f]{64}$ ]] \
        || err "Invalid hotplug installer digest in install state: $installer_digest"

    if dry_run; then
        dim "[DRY-RUN] Would persist install state to $INSTALL_STATE_FILE"
        return 0
    fi

    verify_persistent_release_root "$deployment_root"

    run_sudo_cmd install -d -o 0 -g 0 -m 0755 "$INSTALL_STATE_DIR"
    # This file contains deployment metadata only, never secrets. It is
    # intentionally root-owned 0644 so non-root Docker-group operators can
    # inspect state while all mutation remains privileged.
    run_sudo_cmd bash -c "cat > '$INSTALL_STATE_FILE'" <<EOF
# SealForge install state — read by uninstaller
STATE_VERSION=2
PROJECT_NAME=$PROJECT_NAME
INSTALL_ROOT=$deployment_root
ARTIFACT_SHA256=${ARTIFACT_SHA256:-unknown}
HOTPLUG_HELPER_SHA256=$helper_digest
HOTPLUG_INSTALLER_SHA256=$installer_digest
USB_ENABLED=$usb_enabled
INSTALL_VERSION=${RELEASE_VERSION_RESOLVED:-unknown}
INSTALL_DATE=$(date -u +%Y-%m-%dT%H:%M:%SZ)
EOF
    run_sudo_cmd chown 0:0 "$INSTALL_STATE_FILE"
    run_sudo_cmd chmod 0644 "$INSTALL_STATE_FILE"
    ok "Install state persisted to $INSTALL_STATE_FILE (root:root, mode 0644)"
}

# --- main --------------------------------------------------------------

main() {
    echo ""
    echo "  ╔══════════════════════════════════════════╗"
    echo "  ║        SealForge Installer              ║"
    echo "  ║  Self-Hosted Code Signing Platform      ║"
    echo "  ╚══════════════════════════════════════════╝"
    echo ""

    info "Running preflight checks ..."
    check_linux
    check_arch
    check_docker
    check_compose
    check_command python3
    umask 077
    dry_run && dim "Dry-run mode — no changes will be made."

    local source_dir bundle_tmp_dir="" deployment_root
    local local_commit expected_commit local_artifact_sha256
    local requested_path

    if [[ "${LOCAL_MODE:-false}" == "true" ]]; then
        requested_path="${LOCAL_PATH:-$(pwd)}"
        [[ -d "$requested_path" ]] || err "--local path is not a directory: $requested_path"
        git -C "$requested_path" rev-parse --is-inside-work-tree >/dev/null 2>&1 \
            || err "--local requires a valid git working tree: $requested_path"
        source_dir="$(git -C "$requested_path" rev-parse --show-toplevel 2>/dev/null)" \
            || err "--local: could not resolve the worktree root."
        source_dir="$(realpath -e "$source_dir")"

        local dirty
        dirty="$(git -C "$source_dir" status --porcelain --untracked-files=all 2>/dev/null || true)"
        [[ -z "$dirty" ]] || err "--local checkout is not clean. Resolve these changes first:\n\n$dirty"

        local_commit="$(git -C "$source_dir" rev-parse --verify HEAD 2>/dev/null || true)"
        [[ "$local_commit" =~ ^[0-9a-fA-F]{40}$ ]] || err "--local: could not determine a full HEAD commit."
        local_commit="${local_commit,,}"

        expected_commit="${EXPECTED_COMMIT:-${SEALFORGE_EXPECTED_COMMIT:-}}"
        if [[ -z "$expected_commit" && "${SEALFORGE_VERSION:-}" =~ ^[0-9a-fA-F]{40}$ ]]; then
            expected_commit="${SEALFORGE_VERSION,,}"
        fi
        [[ "$expected_commit" =~ ^[0-9a-fA-F]{40}$ ]] \
            || err "--local requires --expected-commit <full-sha> (or SEALFORGE_EXPECTED_COMMIT)."
        expected_commit="${expected_commit,,}"
        [[ "$local_commit" == "$expected_commit" ]] \
            || err "--local: HEAD $local_commit does not match expected commit $expected_commit."

        local origin_url normalized_origin
        origin_url="$(git -C "$source_dir" remote get-url origin 2>/dev/null || true)"
        [[ -n "$origin_url" ]] || err "--local requires an origin remote for repository identity verification."
        normalized_origin="${origin_url##*@}"
        normalized_origin="${normalized_origin#https://}"
        normalized_origin="${normalized_origin#http://}"
        normalized_origin="${normalized_origin#github.com/}"
        normalized_origin="${normalized_origin#github.com:}"
        normalized_origin="${normalized_origin%.git}"
        [[ "$normalized_origin" == "$RELEASE_REPOSITORY" ]] \
            || err "--local origin identity mismatch: expected github.com/$RELEASE_REPOSITORY, got $origin_url"

        local_artifact_sha256="$(git -C "$source_dir" archive --format=tar HEAD | sha256sum | awk '{print $1}')"
        [[ "$local_artifact_sha256" =~ ^[0-9a-f]{64}$ ]] || err "--local: could not calculate immutable source digest."
        ARTIFACT_SHA256="$local_artifact_sha256"
        ok "Local checkout verified — commit: ${local_commit:0:12}, origin: $RELEASE_REPOSITORY"
    else
        bundle_tmp_dir="$(mktemp -d "${TMPDIR:-/tmp}/sealforge-download.XXXXXX")"
        trap 'rm -rf "$bundle_tmp_dir"' EXIT
        download_bundle "$bundle_tmp_dir"
        source_dir="$bundle_tmp_dir"
        [[ "${BUNDLE_ARTIFACT_SHA256:-}" =~ ^[0-9a-f]{64}$ ]] || err "Verified bundle digest is missing."
        ARTIFACT_SHA256="$BUNDLE_ARTIFACT_SHA256"
    fi

    # Prepare and verify the source while it is still user-writable. Promotion
    # below is the trust-boundary crossing; no user-owned helper is ever passed
    # to sudo.
    setup_env_file "$source_dir"

    local usb_enabled=false
    if [[ "${NO_USB:-false}" == "true" ]]; then
        info "USB token support disabled (--no-usb)."
    elif [[ "${YES_MODE:-false}" == "true" ]]; then
        info "Non-interactive mode — USB token support disabled by default."
    else
        echo ""
        if [[ ! -t 0 ]] && ! redirect_stdin_to_tty; then
            err "Interactive USB selection requires a readable controlling TTY; use --yes or --no-usb."
        fi
        read -r -p "  Enable USB token hotplug support? [y/N]: " usb_choice
        case "$usb_choice" in
            [yY]|[yY][eE][sS]) usb_enabled=true ;;
            *) info "USB token support skipped — base compose only." ;;
        esac
    fi

    promote_to_persistent_root "$source_dir" "$ARTIFACT_SHA256"
    deployment_root="$DEPLOYMENT_ROOT"

    # Prepare recovery state before Compose, host hotplug installation, or USB
    # verification. A failure after any of those privileged side effects can
    # therefore be safely handled by the state-aware uninstaller.
    if [[ "$usb_enabled" == "true" ]]; then
        if dry_run; then
            HOTPLUG_HELPER_SHA256=none
            HOTPLUG_INSTALLER_SHA256=none
            dim "[DRY-RUN] Would validate and persist USB hotplug helper digests before side effects."
        else
            prepare_hotplug_metadata "$deployment_root"
        fi
    else
        HOTPLUG_HELPER_SHA256=none
        HOTPLUG_INSTALLER_SHA256=none
    fi
    persist_install_state "$deployment_root" "$usb_enabled"

    detect_existing "$deployment_root"

    echo ""
    info "Starting SealForge via Docker Compose ..."
    local compose_files=("-f" "$deployment_root/docker-compose.yml")
    if [[ "$usb_enabled" == "true" ]]; then
        compose_files+=("-f" "$deployment_root/docker-compose.usb.yml")
    fi

    if dry_run; then
        dim "[DRY-RUN] docker compose --project-directory $deployment_root -p $PROJECT_NAME ${compose_files[*]} up -d --build"
    else
        docker compose --project-directory "$deployment_root" -p "$PROJECT_NAME" "${compose_files[@]}" up -d --build
        ok "Docker Compose started."
    fi

    if [[ "$usb_enabled" == "true" ]]; then
        echo ""
        install_usb_hotplug "$deployment_root"
        if ! dry_run; then sleep 10; fi
        run_usb_verification "$deployment_root"
    fi

    echo ""
    persist_install_state "$deployment_root" "$usb_enabled"
    echo ""
    health_check

    echo ""
    echo "  ┌──────────────────────────────────────────────────┐"
    echo "  │  SealForge installation complete!               │"
    echo "  │                                                  │"
    echo "  │  Web UI:    https://localhost                    │"
    echo "  │  Health:    https://localhost/health             │"
    echo "  │                                                  │"
    echo "  │  Uninstall: bash uninstall.sh                   │"
    echo "  └──────────────────────────────────────────────────┘"
    echo ""
    trap - EXIT
}

# --- arg parsing -------------------------------------------------------

DRY_RUN=false
YES_MODE=false
NO_USB=false
LOCAL_MODE=false
LOCAL_PATH=""
EXPECTED_COMMIT=""
ALLOW_UNHEALTHY=false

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
            --expected-commit)
                [[ $# -ge 2 && "$2" != -* ]] || err "--expected-commit requires a full commit SHA"
                EXPECTED_COMMIT="$2"
                shift 2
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
fi
