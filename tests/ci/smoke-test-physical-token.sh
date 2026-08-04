#!/usr/bin/env bash
set -euo pipefail

# SealForge physical USB security-token smoke test (owner machines).
#
# ASSUMED USB MODEL (P0-2): device_cgroup_rules + pcscd sidecar, merged on
# main as 5f3507b. No service is privileged; the signing worker runs as
# UID 1654 with no device mapping; the network-isolated sealforge-pcscd
# sidecar owns /dev/bus/usb. This script does NOT apply to the old
# privileged USB override.
#
# VENDOR-NEUTRAL: the PKCS#11 module is user-provided via $PKCS11_MODULE.
# No vendor module name is hardcoded anywhere in this script.
#
# Unlike tests/ci/smoke-test-usb-token.sh (PIN-free, stack must already be
# running), this script:
#   1. verifies host USB visibility (lsusb; usbipd-win prerequisite is
#      documented, and the check skips gracefully when lsusb is absent),
#   2. starts the stack with docker compose (USB override),
#   3. waits for the worker status API to report a detected token,
#   4. verifies the worker hardening contract (non-privileged, UID 1654),
#   5. performs a REAL signing operation with the user-provided module,
#   6. verifies the signature with osslsigncode,
#   7. prints a PASS/FAIL table and tears the stack down cleanly.
#
# The script never asks for, echoes, or prints the token PIN. It reads the PIN
# once from the SMOKE_PIN environment variable and writes it into a transient
# 0600 file under the worker's tmpfs (/dev/shm) for Jsign's --storepass
# file: syntax. The file is deleted immediately after signing — nothing is
# persisted to disk (the legacy plaintext token_pin bind mount was removed).

usage() {
    cat <<'EOF'
Usage: tests/ci/smoke-test-physical-token.sh [OPTIONS]

Options:
  --prod             Also apply docker-compose.prod.yml (production images).
  --project NAME     Use an explicitly named Compose project.
  --keep-running     Do not tear the stack down at the end.
  --no-build         Do not rebuild images (uses existing builds).
  --test-file PATH   Sample file to sign (default: jsign-poc/test-files/test.exe).
  --help             Show this help.

Environment (from .env or the shell):
  PKCS11_MODULE      Container path of the user-provided PKCS#11 module
                     (e.g. /usr/lib/pkcs11/your-module.so). REQUIRED.
  PKCS11_DIR         Host directory mounted to /usr/lib/pkcs11 (default ./pkcs11).
  SMOKE_PIN          The token PIN value, supplied via the environment only.
                     Written to a transient 0600 tmpfs file inside the worker
                     for Jsign's --storepass file: syntax and deleted right
                     after signing (never persisted to disk).
  TOKEN_USB_MATCH    Optional regex to auto-verify the token in lsusb output
                     (e.g. 'eToken|SafeNet'). Not required; the smoke test is
                     vendor-neutral by default.
  JSIGN_ALIAS        Optional certificate alias for Jsign (label on the token).
                     Defaults to WORKER_CERT_THUMBPRINT, then to the first
                     certificate label discovered on the token.

The script must be run from the repository/deployment root (where the
docker-compose files live). On Windows, run it inside the Docker-integrated
WSL 2 distribution after `usbipd attach --wsl` — or use the one-command
PowerShell wrapper tests/ci/smoke-test-physical-token.ps1, which performs
the attach, runs this script in WSL, and optionally detaches afterwards.
EOF
}

# ── Options ─────────────────────────────────────────────────────────────
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
production=false
project_name=""
keep_running=false
build_flag="--build"
test_file="jsign-poc/test-files/test.exe"

while [ "$#" -gt 0 ]; do
    case "$1" in
        --prod)
            production=true
            shift
            ;;
        --project)
            [ "$#" -ge 2 ] || { printf '%s\n' "ERROR: --project requires a value." >&2; exit 2; }
            project_name="$2"
            shift 2
            ;;
        --keep-running)
            keep_running=true
            shift
            ;;
        --no-build)
            build_flag=""
            shift
            ;;
        --test-file)
            [ "$#" -ge 2 ] || { printf '%s\n' "ERROR: --test-file requires a value." >&2; exit 2; }
            test_file="$2"
            shift 2
            ;;
        --help|-h)
            usage
            exit 0
            ;;
        *)
            printf 'ERROR: Unknown option: %s\n' "$1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

cd "$ROOT"

# Load deployment .env so preflight checks see the same values Compose uses.
# .env is shell-safe key=value; do not source any other file.
if [ -f .env ]; then
    set -a
    # shellcheck disable=SC1091
    . ./.env
    set +a
fi

compose=(docker compose)
if [ -n "$project_name" ]; then
    compose+=(--project-name "$project_name")
fi
compose+=(-f docker-compose.yml)
if [ "$production" = true ]; then
    compose+=(-f docker-compose.prod.yml)
fi
compose+=(-f docker-compose.usb.yml)

# ── Result bookkeeping ─────────────────────────────────────────────────
declare -a RESULT_LINES=()
PASS=0
FAIL=0
WARN=0

# Colors (disable under NO_COLOR or non-TTY)
if [ -t 1 ] && [ -z "${NO_COLOR:-}" ]; then
    RED='\033[0;31m'
    GREEN='\033[0;32m'
    YELLOW='\033[1;33m'
    NC='\033[0m'
else
    RED=''
    GREEN=''
    YELLOW=''
    NC=''
fi

pass() {
    printf "${GREEN}PASS${NC}  %s\n" "$1"
    RESULT_LINES+=("$1|PASS")
    PASS=$((PASS + 1))
}

fail() {
    printf "${RED}FAIL${NC}  %s\n" "$1" >&2
    RESULT_LINES+=("$1|FAIL|${2:-}")
    [ -n "${2:-}" ] && printf '       %s\n' "$2" >&2
    FAIL=$((FAIL + 1))
}

warn() {
    printf "${YELLOW}WARN${NC}  %s\n" "$1"
    RESULT_LINES+=("$1|WARN")
    WARN=$((WARN + 1))
}

die() {
    printf "${RED}ERROR${NC} %s\n" "$1" >&2
    exit 1
}

# Tear the stack down on every exit path unless --keep-running was given.
# `up_attempted` covers partial startups: if `up` fails halfway (e.g. a port
# conflict), the containers created so far are still cleaned up.
up_attempted=false
cleanup() {
    if [ "$keep_running" = false ] && [ "$up_attempted" = true ]; then
        printf '%s\n' "Tearing the stack down..."
        "${compose[@]}" down >/dev/null 2>&1 || true
    elif [ "$up_attempted" = false ]; then
        printf '%s\n' "Stack was not started; nothing to tear down."
    fi
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

worker_exec() { # worker_exec <args...> — run a command in the signing worker
    "${compose[@]}" exec -T sealforge-worker-jsign "$@"
}

# ── Step 1: Host prerequisites ─────────────────────────────────────────
printf '%s\n' "== Step 1: Host prerequisites =="

command -v docker >/dev/null 2>&1 || die "docker CLI is not installed"
docker info >/dev/null 2>&1 || die "Docker Engine is not reachable"
pass "docker CLI and Engine are available"

compose_version="$("${compose[@]}" version --short 2>/dev/null | sed 's/^v//')"
if [ -n "$compose_version" ] && printf '%s\n' "2.24.4" "$compose_version" | sort -V -C; then
    pass "Compose version $compose_version (2.24.4+ required for !reset)"
else
    warn "Compose ${compose_version:-unknown} is older than 2.24.4 — the USB override uses the !reset merge tag"
fi

# User-provided PKCS#11 module — required, never vendor-defaulted.
if [ -z "${PKCS11_MODULE:-}" ]; then
    die "PKCS11_MODULE is not set. SealForge is PKCS#11-agnostic; set PKCS11_MODULE in .env (see docs/physical-token-smoke-test.md)."
fi
module_basename="$(basename "$PKCS11_MODULE")"
host_module="${PKCS11_DIR:-./pkcs11}/$module_basename"
if [ ! -f "$host_module" ]; then
    die "PKCS#11 module not found at host path $host_module (expected by PKCS11_MODULE=$PKCS11_MODULE). Place your module under ${PKCS11_DIR:-./pkcs11}/."
fi
pass "user-provided PKCS#11 module present at $host_module"

if [ -z "${SMOKE_PIN:-}" ]; then
    die "SMOKE_PIN is not set. The physical-token smoke test never persists a PIN file; provide the token PIN via the environment only: SMOKE_PIN=... tests/ci/smoke-test-physical-token.sh"
fi
pass "token PIN supplied via SMOKE_PIN environment (never written to host disk)"

[ -f "$test_file" ] || die "sample file not found: $test_file (pass --test-file)"
pass "sample file present: $test_file"

# ── Step 2: Host USB visibility (token attach) ─────────────────────────
printf '%s\n' "== Step 2: Host USB visibility =="

if [ ! -d /dev/bus/usb ]; then
    if uname -r | grep -qi microsoft; then
        die "/dev/bus/usb is absent in this WSL 2 distribution. Attach the token first: 'usbipd attach --wsl --busid <BUSID>' (see docs/physical-token-smoke-test.md)."
    fi
    die "/dev/bus/usb is absent; attach the physical token to the host first."
fi
pass "USB character-device tree present (/dev/bus/usb)"

if command -v lsusb >/dev/null 2>&1; then
    printf '%s\n' "Host USB inventory:"
    lsusb || true
    if [ -n "${TOKEN_USB_MATCH:-}" ]; then
        if lsusb 2>/dev/null | grep -Eqi "$TOKEN_USB_MATCH"; then
            pass "token matched in lsusb (TOKEN_USB_MATCH='$TOKEN_USB_MATCH')"
        else
            fail "token not matched in lsusb" "TOKEN_USB_MATCH='$TOKEN_USB_MATCH' — check the USB connection or the match expression"
        fi
    else
        printf '%s\n' "  (set TOKEN_USB_MATCH to auto-verify the token in lsusb; the script is vendor-neutral by default)"
    fi
else
    # Windows/WSL hosts without usbutils: skip gracefully, the PKCS#11 probe
    # below is the authoritative token check.
    warn "lsusb is not installed — skipping host visibility auto-check (usbipd-win prerequisite documented in docs/physical-token-smoke-test.md)"
fi

# ── Step 3: Start the stack ────────────────────────────────────────────
printf '%s\n' "== Step 3: Starting the stack (USB override) =="

"${compose[@]}" config --quiet || die "effective Compose configuration is invalid"
printf '%s\n' "Running: ${compose[*]} up -d $build_flag"
up_attempted=true
# shellcheck disable=SC2086
"${compose[@]}" up -d $build_flag || die "docker compose up failed — check logs above"
pass "stack started (${compose[*]} up -d $build_flag)"

worker_id="$("${compose[@]}" ps -q sealforge-worker-jsign)"
[ -n "$worker_id" ] || die "sealforge-worker-jsign container is not running"
pcscd_id="$("${compose[@]}" ps -q sealforge-pcscd)"
[ -n "$pcscd_id" ] || die "sealforge-pcscd container is not running"

# ── Step 4: Worker hardening contract ──────────────────────────────────
printf '%s\n' "== Step 4: Worker hardening contract =="

if [ "$(docker inspect --format '{{.HostConfig.Privileged}}' "$worker_id")" = false ]; then
    pass "signing worker is not privileged"
else
    fail "signing worker is privileged" "SEC-REVIEW forbids privileged containers"
fi

case "$(docker inspect --format '{{json .HostConfig.CapDrop}}' "$worker_id")" in
    *ALL*) pass "signing worker drops ALL capabilities" ;;
    *) fail "signing worker does not drop ALL capabilities" ;;
esac

worker_uid="$(worker_exec id -u 2>/dev/null || true)"
if [ "$worker_uid" = "1654" ]; then
    pass "signing worker runs as UID 1654 (docker exec id -u)"
else
    fail "signing worker UID is ${worker_uid:-unknown}" "expected 1654 (SEC-REVIEW non-root contract; check APP_UID)"
fi

# ── Step 5: Wait for token status ──────────────────────────────────────
printf '%s\n' "== Step 5: Waiting for worker token status =="

token_json=""
for _attempt in $(seq 1 60); do
    token_json="$(worker_exec curl -sf http://localhost:8081/api/v1/token-status 2>/dev/null || true)"
    if printf '%s' "$token_json" | grep -Eq '"tokenDetected"[[:space:]]*:[[:space:]]*true' \
        && printf '%s' "$token_json" | grep -Eq '"status"[[:space:]]*:[[:space:]]*"Detected"'; then
        break
    fi
    sleep 2
done

if printf '%s' "$token_json" | grep -Eq '"tokenDetected"[[:space:]]*:[[:space:]]*true'; then
    token_label="$(printf '%s' "$token_json" | sed -n 's/.*"tokenLabel":"\([^"]*\)".*/\1/p')"
    token_serial="$(printf '%s' "$token_json" | sed -n 's/.*"tokenSerialNumber":"\([^"]*\)".*/\1/p')"
    pass "worker reports a detected token (label: ${token_label:-unknown}, serial: ${token_serial:-unknown})"
else
    printf '%s\n' "Last worker token-status output:"
    printf '%s\n' "$token_json" | head -c 2000 || true
    die "worker never reported a detected token within 120s — see docs/physical-token-smoke-test.md (FAIL)"
fi

# ── Step 6: Real signing operation (user-provided module) ──────────────
printf '%s\n' "== Step 6: Signing sample file with the user-provided module =="

module_in_worker="$(worker_exec printenv PKCS11_MODULE 2>/dev/null || true)"
[ -n "$module_in_worker" ] || die "PKCS11_MODULE is not set inside the worker container"
# The PIN is materialized into a transient 0600 file under the worker's tmpfs
# (/dev/shm) purely for Jsign's --storepass file: syntax. It is deleted right
# after signing — never persisted to disk (legacy token_pin bind mount removed).
pin_file_in_worker="/dev/shm/sealforge-smoke-pin"
# Pipe the PIN value (host env) over stdin into the worker's tmpfs; the
# worker shell applies umask 077 so the transient lease is owner-only.
printf '%s' "$SMOKE_PIN" | worker_exec sh -c "umask 077; cat > $pin_file_in_worker" \
    || die "could not materialize transient PIN lease in the worker tmpfs"
cleanup_pin_lease() {
    worker_exec sh -c "rm -f $pin_file_in_worker" 2>/dev/null || true
}
trap cleanup_pin_lease EXIT
thumbprint="$(worker_exec printenv Worker__CertificateThumbprint 2>/dev/null || true)"
if [ -z "$thumbprint" ]; then
    # Fall back to the first certificate thumbprint the worker discovered.
    thumbprint="$(printf '%s' "$token_json" | sed -n 's/.*"tokenCertificateThumbprint":"\([^"]*\)".*/\1/p' | head -n 1)"
    [ -n "$thumbprint" ] && warn "WORKER_CERT_THUMBPRINT unset — using discovered thumbprint $thumbprint for the smoke test"
fi
timestamp_url="$(worker_exec printenv Worker__TimestampUrl 2>/dev/null || true)"

SMOKE_DIR=/tmp/sealforge-physical-smoke
worker_exec sh -c "rm -rf $SMOKE_DIR && mkdir -p $SMOKE_DIR" || die "could not prepare $SMOKE_DIR in the worker"
# docker cp cannot write into a read-only rootfs; pipe the sample file over
# stdin into the worker's tmpfs instead (the worker image is read-only by
# SEC-REVIEW design, with only /tmp writable).
if cat "$test_file" | worker_exec sh -c "cat > $SMOKE_DIR/input.exe" \
    && worker_exec sh -c "test -s $SMOKE_DIR/input.exe"; then
    pass "sample file copied into the worker ($test_file -> $SMOKE_DIR/input.exe)"
else
    die "could not copy the sample file into the worker"
fi

# Jsign 7.x requires the PKCS11 keystore to be a SunPKCS11 configuration
# (name/library/slot) — the raw module path is not accepted. Detect the slot
# that holds the token and write the config into the worker's tmpfs. The
# config is derived from the user-provided module; nothing vendor-specific
# is hardcoded.
slots_output="$(worker_exec pkcs11-tool --module "$module_in_worker" --list-slots 2>/dev/null || true)"
slot_hex="$(printf '%s\n' "$slots_output" | awk '
    /^Slot [0-9]+ \(0x[0-9A-Fa-f]+\)/ { id = $0 }
    /token label/ { match(id, /0x[0-9A-Fa-f]+/); print substr(id, RSTART + 2, RLENGTH - 2); exit }')"
slot_cfg=""
if [ -n "$slot_hex" ]; then
    slot_dec="$(printf '%d' "0x$slot_hex")"
    slot_cfg="slot = $slot_dec"
    pass "token slot identified from pkcs11-tool (slot $slot_dec)"
else
    warn "could not identify the token slot from pkcs11-tool output — leaving slot unspecified (Jsign will use the first slot)"
fi
printf 'name = SealForge-Physical-Token\nlibrary = %s\n%s\n' \
    "$module_in_worker" "$slot_cfg" \
    | worker_exec sh -c "cat > $SMOKE_DIR/pkcs11.cfg" \
    || die "could not write the SunPKCS11 config into the worker"

# Certificate alias: explicit JSIGN_ALIAS wins, then the configured
# PKCS#11 certificate label, then the first certificate label discovered on
# the token. A thumbprint is intentionally not passed as --alias: Jsign's
# PKCS#11 alias is the certificate CKA_LABEL, and the worker maps the
# configured thumbprint to that label internally.
jsign_alias=""
configured_label="$(worker_exec printenv Worker__CertificateLabel 2>/dev/null || true)"
if [ -n "${JSIGN_ALIAS:-}" ]; then
    jsign_alias="$JSIGN_ALIAS"
elif [ -n "$configured_label" ]; then
    jsign_alias="$configured_label"
else
    jsign_alias="$(worker_exec pkcs11-tool --module "$module_in_worker" --list-objects --type cert 2>/dev/null \
        | sed -n 's/.*label:[[:space:]]*\(.*\)/\1/p' | head -n 1)"
fi
[ -n "$jsign_alias" ] || die "could not resolve a PKCS#11 certificate label; set WORKER_CERT_LABEL or JSIGN_ALIAS"

# Build the Jsign invocation (jsign-poc proven pattern):
#   jsign --keystore <sunpkcs11.cfg> --storetype PKCS11
#         [--alias <label-or-thumbprint>] [--tsaurl <tsa>]
#         --storepass file:<pin file> <target>
jsign_args=(--keystore "$SMOKE_DIR/pkcs11.cfg" --storetype PKCS11)
if [ -n "$jsign_alias" ]; then
    jsign_args+=(--alias "$jsign_alias")
fi
jsign_args+=(--storepass "file:$pin_file_in_worker")
if [ -n "$timestamp_url" ]; then
    jsign_args+=(--tsaurl "$timestamp_url")
fi
jsign_args+=("$SMOKE_DIR/input.exe")

# Show the invocation with the PIN file masked (the PIN value never appears).
printf 'Running in worker: jsign'
for _arg in "${jsign_args[@]}"; do
    case "$_arg" in
        file:*) printf ' --storepass file:***' ;;
        *) printf ' %s' "$_arg" ;;
    esac
done
printf '\n'
if worker_exec jsign "${jsign_args[@]}" >/dev/null 2>&1; then
    pass "Jsign signed the sample file through the user-provided PKCS#11 module"
else
    printf '%s\n' "Jsign failure output (retry with the PIN file present and thumbprint correct):"
    worker_exec jsign "${jsign_args[@]}" 2>&1 | tail -n 20 || true
    fail "Jsign signing failed" "see docs/physical-token-smoke-test.md (FAIL troubleshooting)"
fi

# ── Step 7: Signature verification (inside the worker) ─────────────────
printf '%s\n' "== Step 7: Signature verification (osslsigncode) =="

verify_output="$(worker_exec sh -c "
    set -eu
    cd $SMOKE_DIR
    osslsigncode extract-signature -in input.exe -out sig.p7s -pem >/dev/null 2>&1
    openssl pkcs7 -inform PEM -in sig.p7s -print_certs -out cert.pem >/dev/null 2>&1
    osslsigncode verify -CAfile cert.pem input.exe 2>&1
" 2>/dev/null || true)"

if printf '%s' "$verify_output" | grep -Eiq 'signature verification: ok|succeeded'; then
    pass "osslsigncode verified the signature (cryptographic integrity + digest match)"
elif [ -n "$verify_output" ]; then
    printf '%s\n' "$verify_output" | tail -n 15 >&2
    fail "signature verification failed" "see docs/physical-token-smoke-test.md (FAIL troubleshooting)"
else
    fail "signature verification produced no output" "osslsigncode/openssl step failed inside the worker"
fi

# ── Step 8: Token certificate objects (optional soft check) ────────────
printf '%s\n' "== Step 8: Token certificate objects =="

cert_objects="$(worker_exec pkcs11-tool --module "$module_in_worker" --list-objects --type cert 2>&1 || true)"
if printf '%s' "$cert_objects" | grep -Eq 'Certificate Object|certificate'; then
    pass "token exposes certificate objects without login"
else
    warn "token did not list certificate objects without login (normal for some vendors; signing already proved token access)"
fi

# ── Results ────────────────────────────────────────────────────────────
printf '%s\n' ""
printf '%s\n' "========================================="
printf '%s\n' "  PHYSICAL TOKEN SMOKE TEST RESULTS"
printf '%s\n' "========================================="
printf '%-44s | %s\n' "Step" "Status"
printf '%s\n' "---------------------------------------------"
for line in "${RESULT_LINES[@]}"; do
    IFS='|' read -r step status detail <<<"$line"
    printf '%-44s | %s\n' "$step" "$status"
    [ -n "$detail" ] && printf '    %s\n' "$detail"
done
printf '%s\n' "---------------------------------------------"
printf 'Pass: %d   Fail: %d   Warn: %d\n' "$PASS" "$FAIL" "$WARN"
printf '%s\n' "========================================="

if [ "$FAIL" -gt 0 ]; then
    printf "${RED}%s${NC}\n" "Physical token smoke test: FAIL ($FAIL failed). See docs/physical-token-smoke-test.md."
    exit 1
fi
printf "${GREEN}%s${NC}\n" "Physical token smoke test: PASS."
exit 0
