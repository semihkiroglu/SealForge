#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
TEST_ID="${GITHUB_RUN_ID:-local}-$$"
RELEASE_ROOT="/opt/sealforge-ci-${TEST_ID}"
STATE_DIR="/etc/sealforge-ci-${TEST_ID}"
SOURCE_DIR="$(mktemp -d "/tmp/sealforge-installer-harness.XXXXXX")"
ARTIFACT_SHA256="$(printf '%064d' 7)"
umask 077

cleanup() {
    sudo rm -rf -- "$SOURCE_DIR"
    sudo rm -rf -- "$RELEASE_ROOT" "$STATE_DIR"
}
trap cleanup EXIT

fail() {
    printf 'FAIL: %s\n' "$*" >&2
    exit 1
}

pass() {
    printf 'PASS: %s\n' "$*"
}

command -v docker >/dev/null 2>&1 || fail "docker CLI is required"
docker info >/dev/null 2>&1 || fail "Docker Engine is required"
command -v python3 >/dev/null 2>&1 || fail "python3 is required"
command -v minisign >/dev/null 2>&1 || fail "minisign is required"

cat > "$SOURCE_DIR/docker-compose.yml" <<'YAML'
services:
  worker:
    image: alpine
    environment:
      - PKCS11_SLOT=${PKCS11_SLOT:-}
      - Worker__CertificateLabel=${WORKER_CERT_LABEL:-}
      - Worker__CertificateThumbprint=${WORKER_CERT_THUMBPRINT:-}
      - Worker__Pkcs11ExtraLibs=${PKCS11_EXTRA_LIBS:-}
      - Worker__Pkcs11Module=${PKCS11_MODULE:-}
YAML
printf '%s\n' \
    "PKCS11_SLOT='0'" \
    "WORKER_CERT_LABEL='old'" \
    "WORKER_CERT_THUMBPRINT='0000000000000000000000000000000000000000'" \
    "PKCS11_EXTRA_LIBS=''" \
    "PKCS11_MODULE=''" > "$SOURCE_DIR/.env"
mkdir -p "$SOURCE_DIR/deploy/scripts"
cp "$ROOT/deploy/scripts/sealforge-hotplug-install.sh" "$SOURCE_DIR/deploy/scripts/"
cp "$ROOT/deploy/scripts/pcscd-hotplug-rescan" "$SOURCE_DIR/deploy/scripts/"
cp "$ROOT/deploy/scripts/resolve-opensc-module.sh" "$SOURCE_DIR/deploy/scripts/"
printf 'signed payload\n' > "$SOURCE_DIR/payload.txt"
payload_hash="$(sha256sum "$SOURCE_DIR/payload.txt" | awk '{print $1}')"
printf '%s  payload.txt\n' "$payload_hash" > "$SOURCE_DIR/contract-manifest.sha256"
minisign -G -W -f -s "$SOURCE_DIR/contract.key" -p "$SOURCE_DIR/contract.pub" >/dev/null 2>&1
minisign -S -q -s "$SOURCE_DIR/contract.key" -x "$SOURCE_DIR/contract-manifest.sha256.minisig" -m "$SOURCE_DIR/contract-manifest.sha256" >/dev/null 2>&1
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$SOURCE_DIR" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
VERIFY_SIGNATURE "$2/contract-manifest.sha256" "$2/contract.pub"
BASH
printf 'PASS: valid minisign manifest accepted\n'
printf 'tampered\n' >> "$SOURCE_DIR/contract-manifest.sha256"
set +e
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$SOURCE_DIR" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
VERIFY_SIGNATURE "$2/contract-manifest.sha256" "$2/contract.pub"
BASH
signature_rc=$?
set -e
[[ "$signature_rc" == 1 ]] || fail "tampered signed manifest was accepted (rc=$signature_rc)"
printf 'PASS: tampered minisign manifest rejected (rc=%s)\n' "$signature_rc"
for unsafe_path in /absolute/path ../escape foo//bar 'foo\\bar'; do
    unsafe_manifest="$SOURCE_DIR/unsafe-manifest.sha256"
    printf '%s  %s\n' "$payload_hash" "$unsafe_path" > "$unsafe_manifest"
    set +e
    SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$unsafe_manifest" "$SOURCE_DIR" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
verify_manifest "$2" "$3"
BASH
    unsafe_rc=$?
    set -e
    [[ "$unsafe_rc" == 1 ]] || fail "unsafe manifest path was accepted: $unsafe_path"
done
printf 'PASS: manifest safe-relative-path rejection matrix\n'
for invalid_line in \
    "$payload_hash payload.txt" \
    "$(printf '%064X' 10)  payload.txt" \
    "$payload_hash   payload.txt"; do
    printf '%s\n' "$invalid_line" > "$SOURCE_DIR/invalid-manifest.sha256"
    set +e
    SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$SOURCE_DIR/invalid-manifest.sha256" "$SOURCE_DIR" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
verify_manifest "$2" "$3"
BASH
    invalid_rc=$?
    set -e
    [[ "$invalid_rc" == 1 ]] || fail "invalid manifest syntax was accepted: $invalid_line"
done
printf 'PASS: manifest exact two-space/lowercase-hex parser matrix\n'

# Canonical release proof: the signed entry binds path, content, type, and mode;
# then the extracted root is normalized under a restrictive umask.
canonical_fixture="$SOURCE_DIR/canonical-fixture"
mkdir -p "$canonical_fixture/payload" "$canonical_fixture/extracted"
printf 'canonical payload\n' > "$canonical_fixture/payload/payload.txt"
python3 - "$canonical_fixture" <<'PY'
import gzip
import io
import sys
import tarfile
from pathlib import Path

fixture = Path(sys.argv[1])
source = fixture / "payload.txt"
source.write_bytes((fixture / "payload" / "payload.txt").read_bytes())
buffer = io.BytesIO()
with tarfile.open(fileobj=buffer, mode="w") as archive:
    info = tarfile.TarInfo("payload.txt")
    info.mode = 0o640
    info.uid = info.gid = 0
    info.mtime = 0
    info.size = source.stat().st_size
    archive.addfile(info, source.open("rb"))
with (fixture / "sealforge-vtest.tar.gz").open("wb") as output:
    with gzip.GzipFile(filename="", mode="wb", fileobj=output, mtime=0) as compressed:
        compressed.write(buffer.getvalue())
PY
member_digest="$(sha256sum "$canonical_fixture/payload.txt" | awk '{print $1}')"
canonical_digest="$(python3 - "$member_digest" <<'PY'
import hashlib
import sys
h = hashlib.sha256()
h.update(b"payload.txt\0f\0")
h.update(b"0640\0")
h.update(sys.argv[1].encode("ascii"))
h.update(b"\n")
print(h.hexdigest())
PY
)"
printf '# canonical fixture v2\n%s  0640  a  sealforge-vtest.tar.gz\n%s  0640  f  payload.txt\n' \
    "$canonical_digest" "$member_digest" > "$canonical_fixture/install-manifest.sha256"
cp "$canonical_fixture/install-manifest.sha256" "$canonical_fixture/extracted/install-manifest.sha256"
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$canonical_fixture" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
fixture="$2"
mkdir -p "$fixture/extracted"
umask 077
tar --no-same-owner --no-same-permissions -xzf "$fixture/sealforge-vtest.tar.gz" -C "$fixture/extracted"
actual_digest="$(canonical_release_digest "$fixture/install-manifest.sha256" \
    "$fixture/sealforge-vtest.tar.gz" sealforge-vtest.tar.gz)"
[[ "$actual_digest" == "$(sed -n '2p' "$fixture/install-manifest.sha256" | cut -d' ' -f1)" ]] || exit 1
verify_manifest "$fixture/install-manifest.sha256" "$fixture/extracted"
normalize_release_modes "$fixture/extracted"
verify_release_mode_contract "$fixture/extracted"
[[ "$(stat -c '%a' "$fixture/extracted/payload.txt")" == 640 ]] || exit 1
BASH
pass "canonical tarball content/type/mode digest and extracted manifest verification"

# Same bytes with a different tar mode must not validate against the signed
# canonical digest.
python3 - "$canonical_fixture" <<'PY'
import gzip
import io
import sys
import tarfile
from pathlib import Path

fixture = Path(sys.argv[1])
data = (fixture / "payload.txt").read_bytes()
buffer = io.BytesIO()
with tarfile.open(fileobj=buffer, mode="w") as archive:
    info = tarfile.TarInfo("payload.txt")
    info.mode = 0o750
    info.uid = info.gid = 0
    info.mtime = 0
    info.size = len(data)
    archive.addfile(info, io.BytesIO(data))
with (fixture / "mode-tampered.tar.gz").open("wb") as output:
    with gzip.GzipFile(filename="", mode="wb", fileobj=output, mtime=0) as compressed:
        compressed.write(buffer.getvalue())
PY
set +e
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$canonical_fixture" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
canonical_release_digest "$2/install-manifest.sha256" "$2/mode-tampered.tar.gz" sealforge-vtest.tar.gz >/dev/null
BASH
mode_rc=$?
set -e
[[ "$mode_rc" == 1 ]] || fail "mode metadata tampering was accepted (rc=$mode_rc)"
pass "mode-metadata negative test rejected same bytes with altered mode (rc=$mode_rc)"

# GitHub Release asset download proof.
# - With GITHUB_TOKEN: authenticated API path (releases/tags + assets/{id}).
# - Without GITHUB_TOKEN: public direct asset URL (releases/download/...).
# The fake curl asserts both URL shapes and header behavior.
api_fake_dir="$SOURCE_DIR/fake-curl"
mkdir -p "$api_fake_dir"
cat > "$api_fake_dir/curl" <<'CURL'
#!/usr/bin/env bash
set -Eeuo pipefail
printf '%s\n' "$*" >> "${FAKE_CURL_CAPTURE:?}"
out=""
previous=""
for arg in "$@"; do
    [[ "$previous" == -o ]] && out="$arg"
    previous="$arg"
done
case "$*" in
    *releases/tags/*) payload='{"assets":[{"name":"fixture.tar.gz","id":123}]}' ;;
    */assets/123*) payload='fixture-bytes' ;;
    *releases/download/*) payload='fixture-bytes' ;;
    *) printf 'unexpected fake curl URL: %s\n' "$*" >&2; exit 1 ;;
esac
if [[ -n "$out" ]]; then
    printf '%s\n' "$payload" > "$out"
else
    printf '%s\n' "$payload"
fi
CURL
chmod 0755 "$api_fake_dir/curl"
api_capture="$SOURCE_DIR/curl-capture"
api_destination="$SOURCE_DIR/fixture.tar.gz"
PATH="$api_fake_dir:$PATH" FAKE_CURL_CAPTURE="$api_capture" GITHUB_TOKEN=SENTINEL \
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$api_destination" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
download_release_asset v1.0.0-beta.5 fixture.tar.gz "$2"
BASH
python3 - "$api_capture" <<'PY'
import sys
text = open(sys.argv[1], encoding="utf-8").read()
assert "releases/tags/v1.0.0-beta.5" in text, text
assert "assets/123" in text, text
assert "Authorization: Bearer SENTINEL" in text, text
PY
[[ "$(python3 -c 'from pathlib import Path; print(Path(__import__("sys").argv[1]).read_text())' "$api_destination")" == "fixture-bytes"* ]] || fail "release asset payload was not downloaded"
printf 'PASS: private release asset download uses authenticated API with token header\n'
# Same download without a token (public release path) must use the direct
# asset URL and send no Authorization header.
api_capture2="$SOURCE_DIR/curl-capture2"
rm -f "$api_capture2" "$api_destination"
PATH="$api_fake_dir:$PATH" FAKE_CURL_CAPTURE="$api_capture2" \
SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$api_destination" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
download_release_asset v1.0.0-beta.5 fixture.tar.gz "$2"
BASH
python3 - "$api_capture2" <<'PY'
import sys
text = open(sys.argv[1], encoding="utf-8").read()
assert "releases/download/v1.0.0-beta.5/fixture.tar.gz" in text, text
assert "Authorization" not in text, text
PY
[[ "$(python3 -c 'from pathlib import Path; print(Path(__import__("sys").argv[1]).read_text())' "$api_destination")" == "fixture-bytes"* ]] || fail "public asset payload was not downloaded"
printf 'PASS: public release asset download uses direct URL with no token\n'
rm -f "$SOURCE_DIR/contract.key" "$SOURCE_DIR/contract.pub" "$SOURCE_DIR/contract-manifest.sha256" "$SOURCE_DIR/contract-manifest.sha256.minisig" "$SOURCE_DIR/payload.txt" "$api_capture" "$api_capture2" "$api_destination"
rm -rf "$api_fake_dir"

# Local linked-worktree acceptance: `.git` is a file in a linked worktree, so
# only git rev-parse/is-inside-work-tree must be used by the installer.
linked_repo="$SOURCE_DIR/linked-repo"
linked_tree="$SOURCE_DIR/linked-tree"
mkdir -p "$linked_repo"
git -C "$linked_repo" init -q
git -C "$linked_repo" config user.email harness@example.invalid
git -C "$linked_repo" config user.name harness
printf 'services:\n  worker:\n    image: alpine\n' > "$linked_repo/docker-compose.yml"
printf 'TEST=1\n' > "$linked_repo/.env.example"
git -C "$linked_repo" add docker-compose.yml .env.example
git -C "$linked_repo" commit -q -m 'harness fixture'
git -C "$linked_repo" remote add origin https://github.com/semihkiroglu/SealForge.git
git -C "$linked_repo" worktree add -q -b harness-linked "$linked_tree" HEAD
linked_commit="$(git -C "$linked_tree" rev-parse HEAD)"
bash "$ROOT/install.sh" --dry-run --yes --no-usb --local "$linked_tree" --expected-commit "$linked_commit" >/dev/null
[[ -f "$linked_tree/.git" ]] || fail "linked worktree fixture did not use a .git file"
pass "linked worktree accepted with exact commit pin"

# A dry-run with an explicit USB=yes answer must remain non-destructive and
# must not validate the temporary staging path as a persistent root.
dryrun_usb_log="$SOURCE_DIR/dryrun-usb.log"
set +e
printf 'y\n\n\n\n\n\n\n' | script -qec "bash \"$ROOT/install.sh\" --dry-run --local \"$linked_tree\" --expected-commit \"$linked_commit\"" "$dryrun_usb_log" >/dev/null 2>&1
dryrun_usb_rc=$?
set -e
[[ "$dryrun_usb_rc" == 0 ]] || fail "dry-run USB=yes path failed (rc=$dryrun_usb_rc)"
grep -q 'Would validate and persist USB hotplug helper digests' "$dryrun_usb_log" \
    || fail "dry-run USB=yes path did not reach the guarded digest step"
pass "dry-run USB=yes path stays non-destructive"

# A clean but stale checkout must be rejected even when SEALFORGE_VERSION is
# unset. An untracked file must also fail before any deployment side effect.
stale_commit="$linked_commit"
git -C "$linked_repo" commit --allow-empty -q -m 'stale-pin fixture'
current_repo_commit="$(git -C "$linked_repo" rev-parse HEAD)"
set +e
bash "$ROOT/install.sh" --dry-run --yes --no-usb --local "$linked_repo" --expected-commit "$stale_commit" \
    >/tmp/sealforge-stale-local.out 2>&1
stale_rc=$?
set -e
[[ "$stale_rc" == 1 ]] || fail "stale clean local checkout was accepted (rc=$stale_rc)"
grep -q "$stale_commit" /tmp/sealforge-stale-local.out \
    || fail "stale local rejection omitted the expected commit"
pass "stale clean local checkout rejected (rc=$stale_rc; HEAD=$current_repo_commit)"

printf 'untracked\n' > "$linked_repo/untracked-fixture.txt"
set +e
bash "$ROOT/install.sh" --dry-run --yes --no-usb --local "$linked_repo" --expected-commit "$current_repo_commit" \
    >/tmp/sealforge-untracked-local.out 2>&1
untracked_rc=$?
set -e
rm -f "$linked_repo/untracked-fixture.txt"
[[ "$untracked_rc" == 1 ]] || fail "untracked local checkout was accepted (rc=$untracked_rc)"
grep -q 'untracked-fixture.txt' /tmp/sealforge-untracked-local.out \
    || fail "untracked local rejection omitted the filename"
pass "untracked local checkout rejected (rc=$untracked_rc)"

# --no-usb is the documented no-TTY path: interactive prompts must not be
# reached, while exact commit and origin checks still run.
bash "$ROOT/install.sh" --dry-run --no-usb --local "$linked_tree" --expected-commit "$linked_commit" \
    </dev/null >/dev/null
pass "no-TTY local installer path accepted with --no-usb"

# only the CLI dispatcher disabled and an isolated non-temporary release root.
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$STATE_DIR/install-state" \
bash -s -- "$ROOT" "$SOURCE_DIR" "$ARTIFACT_SHA256" <<'BASH'
set -Eeuo pipefail
root="$1"
source_dir="$2"
artifact="$3"
source "$root/install.sh"

DRY_RUN=false
ARTIFACT_SHA256="$artifact"
safe_env_write "$source_dir/.env" WORKER_CERT_LABEL "Audit #Label \${HOME} and 'quoted'"
verify_effective_compose_value "$source_dir/.env" WORKER_CERT_LABEL "Audit #Label \${HOME} and 'quoted'"
safe_env_write "$source_dir/.env" PKCS11_SLOT "7"
safe_env_write "$source_dir/.env" WORKER_CERT_THUMBPRINT "85AADC6657F7BE59F4462174EF50AAB4A4AE3F54"
safe_env_write "$source_dir/.env" PKCS11_EXTRA_LIBS "/usr/lib/libone.so,/usr/lib/libtwo.so"
safe_env_write "$source_dir/.env" PKCS11_MODULE "/usr/lib/vendor/pkcs11.so"
printf 'PKCS11_SLOT=99\n' >> "$source_dir/.env"
safe_env_write "$source_dir/.env" PKCS11_SLOT "8"
[[ "$(count_matching_lines '^PKCS11_SLOT=' "$source_dir/.env")" == 1 ]] \
    || fail "duplicate PKCS11_SLOT active lines survived safe_env_write"
python3 - "$source_dir/.env" <<'PY'
from pathlib import Path
import sys
path = Path(sys.argv[1])
lines = [line for line in path.read_text().splitlines() if not line.lstrip().startswith("PKCS11_SLOT=")]
path.write_text("\n".join(lines) + "\n")
PY
safe_env_write "$source_dir/.env" PKCS11_SLOT "9"
empty_env="$source_dir/empty.env"
: > "$empty_env"
[[ "$(count_matching_lines '^PKCS11_SLOT=' "$empty_env")" == 0 ]] \
    || fail "empty env count did not normalize to zero"
printf 'PASS: dotenv five-key matrix, duplicate cleanup, missing-key insertion, and effective Compose round-trip\n'
# First install carries slot 7 into the persistent root.
safe_env_write "$source_dir/.env" PKCS11_SLOT "7"
HOTPLUG_HELPER_SHA256="$(sha256sum "$source_dir/deploy/scripts/pcscd-hotplug-rescan" | awk '{print $1}')"
HOTPLUG_INSTALLER_SHA256="$(sha256sum "$source_dir/deploy/scripts/sealforge-hotplug-install.sh" | awk '{print $1}')"
promote_to_persistent_root "$source_dir" "$artifact"
[[ "$DEPLOYMENT_ROOT" == "$RELEASE_ROOT_BASE/$artifact" ]]
printf 'STAGING_COMPOSE_MODE=%s TARGET_COMPOSE_MODE=%s TARGET_ENV_MODE=%s\n' \
    "$(stat -c '%u:%g:%a' "$source_dir/docker-compose.yml")" \
    "$(sudo stat -c '%u:%g:%a' "$DEPLOYMENT_ROOT/docker-compose.yml")" \
    "$(sudo stat -c '%u:%g:%a' "$DEPLOYMENT_ROOT/.env")"
[[ "$(sudo stat -c '%a' "$DEPLOYMENT_ROOT/docker-compose.yml")" == 640 ]] \
    || fail "promoted Compose file did not receive the normal-file mode"
[[ "$(sudo stat -c '%a' "$DEPLOYMENT_ROOT/.env")" == 640 ]] \
    || fail "promoted .env did not receive the docker-group read mode"
if (( EUID == 0 )); then
    sudo -u nobody docker compose \
        --project-directory "$DEPLOYMENT_ROOT" \
        -f "$DEPLOYMENT_ROOT/docker-compose.yml" config --quiet
else
    docker compose \
        --project-directory "$DEPLOYMENT_ROOT" \
        -f "$DEPLOYMENT_ROOT/docker-compose.yml" config --quiet
fi
printf 'NON_ROOT_COMPOSE_CONFIG_RC=0\n'
persist_install_state "$DEPLOYMENT_ROOT" true
verify_persistent_release_root "$DEPLOYMENT_ROOT"
# Same artifact reinstall edits staging to slot 8 and must update the real
# target, not only the temporary bundle directory.
safe_env_write "$source_dir/.env" PKCS11_SLOT "8"
promote_to_persistent_root "$source_dir" "$artifact"
target_slot="$(sudo awk -F= '/^PKCS11_SLOT=/{print $2; exit}' "$DEPLOYMENT_ROOT/.env")"
printf 'REINSTALL_BEFORE=7 STAGING_AFTER_EDIT=8 TARGET_AFTER_SECOND_PROMOTE=%s\n' "$target_slot"
[[ "$target_slot" == "'8'" ]] || fail "same-artifact reinstall left target .env at the old slot"
pass() { :; }
pass "same-artifact reinstall atomically carries new .env token value to target"
printf 'production installer functions passed: root=%s\n' "$DEPLOYMENT_ROOT"
BASH

root_dir="$RELEASE_ROOT/parent-a/parent-b/releases/$ARTIFACT_SHA256"
state_file="$STATE_DIR/install-state"
[[ -d "$root_dir" ]] || fail "persistent release root was not created"
[[ "$(stat -c '%u' "$root_dir")" == 0 ]] || fail "persistent release root is not root-owned"
[[ "$(stat -c '%a' "$root_dir")" =~ ^[0-7]+$ ]] || fail "persistent release mode unreadable"
[[ $((8#$(stat -c '%a' "$root_dir") & 0022)) -eq 0 ]] || fail "persistent release root is group/other writable"
for intermediate_parent in \
    "$RELEASE_ROOT" \
    "$RELEASE_ROOT/parent-a" \
    "$RELEASE_ROOT/parent-a/parent-b"; do
    [[ -d "$intermediate_parent" ]] || fail "intermediate release parent was not created: $intermediate_parent"
    [[ "$(stat -c '%u' "$intermediate_parent")" == "0" ]] \
        || fail "intermediate release parent is not root-owned: $intermediate_parent"
    [[ "$(stat -c '%a' "$intermediate_parent")" == "750" ]] \
        || fail "intermediate release parent mode is not 0750: $intermediate_parent"
    if getent group docker >/dev/null 2>&1; then
        [[ "$(stat -c '%G' "$intermediate_parent")" == "docker" ]] \
            || fail "intermediate release parent is not docker-group traversable: $intermediate_parent"
    else
        [[ "$(stat -c '%g' "$intermediate_parent")" == "0" ]] \
            || fail "intermediate release parent group is not root-owned: $intermediate_parent"
    fi
done
pass "intermediate release parents are root-owned, mode 0750, and docker-group traversable"
[[ "$(stat -c '%a' "$state_file")" == 644 ]] || fail "install state is not mode 0644"
state_probe="$(sudo -u nobody python3 -c 'from pathlib import Path; print(Path(__import__("sys").argv[1]).read_text().splitlines()[0])' "$state_file")"
[[ "$state_probe" == "# SealForge install state"* ]] || fail "non-root state read probe failed"
pass "persistent root, state permissions, and non-root read"

# The uninstaller dry-run must be executable on a clean host when an injected
# state fixture is present; it must not depend on /etc/sealforge/install-state.
dryrun_fake_bin="$SOURCE_DIR/dryrun-fake-bin"
mkdir -p "$dryrun_fake_bin"
cat > "$dryrun_fake_bin/docker" <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail
case "${1:-}" in
    compose|ps|volume) exit 0 ;;
    *) exit 1 ;;
esac
DOCKER
chmod 0755 "$dryrun_fake_bin/docker"
PATH="$dryrun_fake_bin:$PATH" \
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash "$ROOT/uninstall.sh" --dry-run --yes >/dev/null
pass "uninstaller dry-run works with an injected state fixture"

# Mutable-helper fail-closed proof: tampering a root-owned helper must stop
# before the sudo execution boundary.
tampered_helper="$root_dir/deploy/scripts/pcscd-hotplug-rescan"
sudo python3 -c 'from pathlib import Path; p=Path(__import__("sys").argv[1]); p.write_bytes(p.read_bytes()+b"\\n# tampered\\n")' "$tampered_helper"
fake_sudo_dir="$SOURCE_DIR/fake-sudo"
mkdir -p "$fake_sudo_dir"
cat > "$fake_sudo_dir/sudo" <<'SUDO'
#!/usr/bin/env bash
printf 'MUTABLE_HELPER_EXECUTED\n' > "${FAKE_SUDO_MARKER:?}"
exec "$@"
SUDO
chmod 0755 "$fake_sudo_dir/sudo"
fake_sudo_marker="$SOURCE_DIR/fake-sudo-marker"
set +e
PATH="$fake_sudo_dir:$PATH" FAKE_SUDO_MARKER="$fake_sudo_marker" \
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash -s -- "$ROOT" <<'BASH'
set -Eeuo pipefail
source "$1/uninstall.sh"
load_install_state
remove_usb_hotplug
BASH
actual=$?
set -e
[[ "$actual" == 1 ]] || fail "tampered helper was not rejected (rc=$actual)"
[[ ! -e "$fake_sudo_marker" ]] || fail "mutable helper crossed fake sudo boundary"
pass "mutable helper digest mismatch rejected before sudo"

# Uninstaller source-only path: parse state without sourcing it, then verify the
# release-root digest contract before any Compose/helper operation.
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash -s -- "$ROOT" "$root_dir" "$ARTIFACT_SHA256" <<'BASH'
set -Eeuo pipefail
root="$1"
expected_root="$2"
expected_artifact="$3"
source "$root/uninstall.sh"
load_install_state
[[ "$INSTALL_ROOT" == "$expected_root" ]]
[[ "$ARTIFACT_SHA256" == "$expected_artifact" ]]
printf 'production uninstaller functions passed: root=%s\n' "$INSTALL_ROOT"
BASH
pass "uninstaller state parser and root validation"

# Volume side-effect proof: the production selector must remove only the
# requested compose-labeled class and must not match a foreign artifact by
# name. This invokes prompt_remove_volumes(), not a reimplemented selector.
volume_bin="$SOURCE_DIR/volume-fake-bin"
volume_marker="$SOURCE_DIR/removed-volumes"
mkdir -p "$volume_bin"
cat > "$volume_bin/docker" <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail
if [[ "${1:-}" != volume ]]; then
    exit 1
fi
case "${2:-}" in
    ls)
        printf 'sealforge_pgdata\nsealforge_artifacts\n'
        ;;
    inspect)
        case "${3:-}" in
            sealforge_pgdata) printf 'pgdata\n' ;;
            sealforge_artifacts) printf 'artifacts\n' ;;
            *) exit 1 ;;
        esac
        ;;
    rm)
        printf '%s\n' "${3:-}" >> "${VOLUME_MARKER:?}"
        ;;
    *) exit 1 ;;
esac
DOCKER
chmod 0755 "$volume_bin/docker"
PATH="$volume_bin:$PATH" VOLUME_MARKER="$volume_marker" \
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash -s -- "$ROOT" <<'BASH'
set -Eeuo pipefail
source "$1/uninstall.sh"
YES_MODE=true
REMOVE_DATA=true
REMOVE_ALL_DATA=false
PROJECT_NAME=sealforge
prompt_remove_volumes
BASH
[[ "$(tr -d '\n' < "$volume_marker")" == sealforge_pgdata ]] \
    || fail "label-scoped volume removal touched the wrong volume"
pass "label-scoped volume side effect removes only pgdata"

# Compose-down verifier matrix: a verifier error or remaining label-scoped
# container fails; an already-stopped project with no remaining container is
# allowed to complete after the explicit check.
fake_bin="$SOURCE_DIR/fake-bin"
mkdir -p "$fake_bin"
cat > "$fake_bin/docker" <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail
mode="${FAKE_DOCKER_MODE:-verifier-fail}"
if [[ "${1:-}" == compose ]]; then
    [[ "$mode" == down-fail || "$mode" == verifier-fail ]] && exit 1
    exit 0
fi
if [[ "${1:-}" == ps ]]; then
    case "$mode" in
        verifier-fail) exit 1 ;;
        stale) printf 'sealforge-web\n'; exit 0 ;;
        down-fail|clean) exit 0 ;;
    esac
fi
exit 1
DOCKER
chmod 0755 "$fake_bin/docker"
for mode in verifier-fail stale; do
    set +e
    PATH="$fake_bin:$PATH" FAKE_DOCKER_MODE="$mode" \
    SEALFORGE_SOURCE_ONLY=true \
    SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
    SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
    SEALFORGE_INSTALL_STATE_FILE="$state_file" \
    bash -s -- "$ROOT" <<'BASH'
set -Eeuo pipefail
source "$1/uninstall.sh"
DRY_RUN=false
load_install_state
compose_down
BASH
    actual=$?
    set -e
    [[ "$actual" == 1 ]] || fail "compose-down mode $mode unexpectedly returned rc=$actual"
    pass "compose-down mode $mode fails closed (rc=$actual)"
done
set +e
PATH="$fake_bin:$PATH" FAKE_DOCKER_MODE=down-fail \
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash -s -- "$ROOT" <<'BASH'
set -Eeuo pipefail
source "$1/uninstall.sh"
DRY_RUN=false
load_install_state
compose_down
BASH
actual=$?
set -e
[[ "$actual" == 0 ]] || fail "compose-down clean-after-error mode returned rc=$actual"
pass "compose-down clean-after-error verification succeeds (rc=$actual)"

# Installer rc matrix: smoke rc=2 is advisory and returns to the install flow;
# smoke rc=1 remains a hardening failure and terminates the function.
mkdir -p "$SOURCE_DIR/tests/ci"
for smoke_rc in 2 1; do
    printf '#!/usr/bin/env bash\nexit %s\n' "$smoke_rc" > "$SOURCE_DIR/tests/ci/smoke-test-usb-token.sh"
    chmod 0755 "$SOURCE_DIR/tests/ci/smoke-test-usb-token.sh"
    set +e
    SEALFORGE_SOURCE_ONLY=true bash -s -- "$ROOT" "$SOURCE_DIR" <<'BASH'
set -Eeuo pipefail
root="$1"
source_dir="$2"
source "$root/install.sh"
DRY_RUN=false
run_usb_verification "$source_dir"
BASH
    actual=$?
    set -e
    if [[ "$smoke_rc" == 2 ]]; then
        [[ "$actual" == 0 ]] || fail "installer treated smoke rc=2 as fatal"
    else
        [[ "$actual" == 1 ]] || fail "installer did not fail closed on smoke rc=1"
    fi
    pass "installer smoke rc=$smoke_rc contract (function rc=$actual)"
done

# Real bundle-mode USB proof: the standalone bootstrap lives in a directory
# without deploy/, while the extracted verified bundle contains the resolver
# and smoke script. This catches accidental SCRIPT_DIR coupling.
standalone_bootstrap="$SOURCE_DIR/standalone-bootstrap"
bundle_fixture="$SOURCE_DIR/bundle-fixture"
bundle_extract="$SOURCE_DIR/extracted-verified-bundle"
mkdir -p "$standalone_bootstrap" "$bundle_fixture/deploy/scripts" "$bundle_fixture/tests/ci" "$bundle_extract"
cp "$ROOT/install.sh" "$standalone_bootstrap/install.sh"
cp "$ROOT/deploy/scripts/resolve-opensc-module.sh" "$bundle_fixture/deploy/scripts/"
cat > "$bundle_fixture/tests/ci/smoke-test-usb-token.sh" <<'SMOKE'
#!/usr/bin/env bash
set -Eeuo pipefail
[[ "${SEALFORGE_OPENSC_MODULE_PATH:-}" == /usr/lib/aarch64-linux-gnu/opensc-pkcs11.so ]] || exit 1
exit 2
SMOKE
chmod 0755 "$bundle_fixture/tests/ci/smoke-test-usb-token.sh"
tar -czf "$SOURCE_DIR/verified-release-bundle.tar.gz" -C "$bundle_fixture" .
tar -xzf "$SOURCE_DIR/verified-release-bundle.tar.gz" -C "$bundle_extract"
set +e
SEALFORGE_SOURCE_ONLY=true SEALFORGE_TEST_ARCH=aarch64 \
SEALFORGE_ALLOW_MISSING_OPENSC_MODULE=true \
bash -s -- "$standalone_bootstrap/install.sh" "$bundle_extract" <<'BASH'
set -Eeuo pipefail
source "$1"
DRY_RUN=false
run_usb_verification "$2"
BASH
bundle_usb_rc=$?
set -e
printf 'BUNDLE_USB_RC=%s\n' "$bundle_usb_rc"
[[ "$bundle_usb_rc" == 0 ]] || fail "standalone bootstrap could not run USB verification from extracted bundle"
pass "bundle-mode USB smoke uses the extracted verified bundle (rc=0)"

# Architecture matrix uses the shared resolver, not an amd64-only fallback.
for arch in x86_64 aarch64 arm64; do
    resolved="$(SEALFORGE_TEST_ARCH="$arch" SEALFORGE_ALLOW_MISSING_OPENSC_MODULE=true \
        "$ROOT/deploy/scripts/resolve-opensc-module.sh")"
    case "$arch" in
        x86_64) [[ "$resolved" == /usr/lib/x86_64-linux-gnu/opensc-pkcs11.so ]] ;;
        aarch64|arm64) [[ "$resolved" == /usr/lib/aarch64-linux-gnu/opensc-pkcs11.so ]] ;;
    esac
    pass "OpenSC resolver $arch -> $resolved"
done
module_fixture="$SOURCE_DIR/opensc-pkcs11.so"
printf 'module\n' > "$module_fixture"
resolved="$(SEALFORGE_OPENSC_MODULE_PATH="$module_fixture" "$ROOT/deploy/scripts/resolve-opensc-module.sh")"
[[ "$resolved" == "$module_fixture" ]] || fail "explicit existing OpenSC module path was not preserved"
pass "OpenSC resolver uses an explicit existing module path"

# Fail-closed signature primitive: a configured but missing key cannot pass.
set +e
SEALFORGE_SOURCE_ONLY=true SEALFORGE_PUBKEY=/does/not/exist \
bash -s -- "$ROOT" <<'BASH'
set -Eeuo pipefail
source "$1/install.sh"
VERIFY_SIGNATURE /dev/null
BASH
signature_rc=$?
set -e
[[ "$signature_rc" -ne 0 ]] || fail "VERIFY_SIGNATURE accepted a missing configured public key"
pass "VERIFY_SIGNATURE missing-key rejection (rc=$signature_rc)"

# The state directory must not equal the release root; otherwise the backup is
# deleted together with the release tree. This is a separate equality fixture,
# not merely a descendant-path check.
set +e
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$root_dir" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash -s -- "$ROOT" "$root_dir" <<'BASH'
set -Eeuo pipefail
root="$1"
source "$root/uninstall.sh"
INSTALL_ROOT="$2"
verify_env_backup_boundary
BASH
equality_rc=$?
set -e
[[ "$equality_rc" == 1 ]] || fail "state-dir equality boundary was accepted (rc=$equality_rc)"
printf 'STATE_DIR_EQUALITY_RC=%s\n' "$equality_rc"
pass "state-dir equality boundary rejected before backup creation (rc=$equality_rc)"

# Real uninstall lifecycle proof: the backup survives removal of the release
# root and is removed only by --remove-env-bak.
SEALFORGE_SOURCE_ONLY=true \
SEALFORGE_RELEASE_ROOT="$RELEASE_ROOT/parent-a/parent-b/releases" \
SEALFORGE_INSTALL_STATE_DIR="$STATE_DIR" \
SEALFORGE_INSTALL_STATE_FILE="$state_file" \
bash -s -- "$ROOT" <<'BASH'
set -Eeuo pipefail
root="$1"
source "$root/uninstall.sh"
DRY_RUN=false
REMOVE_ENV_BAK=false
load_install_state
verify_env_backup_boundary
backup_env
remove_env
backup_file="$(env_backup_file)"
sudo test -f "$backup_file"
printf 'ENVBAK_BEFORE_ROOT_REMOVE=PRESENT\n'
remove_release_root_and_state
[[ ! -d "$INSTALL_ROOT" ]] || { printf 'release root still exists\n' >&2; exit 1; }
sudo test -f "$backup_file"
printf 'ENVBAK_AFTER_ROOT_REMOVE=PRESENT ROOT_AFTER_REMOVE=GONE\n'
REMOVE_ENV_BAK=true
remove_env
if sudo test -f "$backup_file"; then
    printf 'explicit backup removal failed\n' >&2
    exit 1
fi
printf 'ENVBAK_AFTER_EXPLICIT_REMOVE=GONE\n'
BASH

printf 'Installer contract harness passed.\n'
