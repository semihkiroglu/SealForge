#!/usr/bin/env bash
set -euo pipefail

# Physical USB security-token smoke test.
#
# This script never asks for or prints the token PIN. It verifies the host USB
# attachment, Compose hardening, the pcscd Unix socket, CCID reader discovery,
# vendor PKCS#11 module dependencies, and token-slot enumeration.
#
# Start the stack first; see docs/deployment-docker-compose.md.

usage() {
    cat <<'EOF'
Usage: tests/ci/smoke-test-usb-token.sh [--prod] [--project NAME]

  --prod          Check base + production + USB overrides.
  --project NAME  Select an explicitly named Compose project.
  --help          Show this help.

The stack must already be running with docker-compose.usb.yml.
No PIN is read, passed, or printed by this test.
EOF
}

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
production=false
project_name=""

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

compose=(docker compose)
if [ -n "$project_name" ]; then
    compose+=(--project-name "$project_name")
fi
compose+=(-f docker-compose.yml)
if [ "$production" = true ]; then
    compose+=(-f docker-compose.prod.yml)
fi
compose+=(-f docker-compose.usb.yml)

fail() {
    printf 'FAIL: %s\n' "$1" >&2
    printf '%s\n' "Inspect pcscd with: ${compose[*]} logs --no-color --tail 100 sealforge-pcscd" >&2
    exit 1
}

pass() {
    printf 'PASS: %s\n' "$1"
}

command -v docker >/dev/null 2>&1 || fail "docker CLI is not installed"
docker info >/dev/null 2>&1 || fail "Docker Engine is not reachable"
"${compose[@]}" config --quiet || fail "effective Compose configuration is invalid"

[ -d /dev/bus/usb ] || fail "/dev/bus/usb is absent; attach the token to Linux/WSL 2 first"
usb_node="$(find /dev/bus/usb -type c -print -quit 2>/dev/null || true)"
[ -n "$usb_node" ] || fail "/dev/bus/usb contains no character devices"
pass "host USB character-device tree is present ($usb_node)"

if command -v lsusb >/dev/null 2>&1; then
    printf '%s\n' "Host USB inventory:"
    lsusb
fi

pcscd_id="$("${compose[@]}" ps -q sealforge-pcscd)"
worker_id="$("${compose[@]}" ps -q sealforge-worker-jsign)"
[ -n "$pcscd_id" ] || fail "sealforge-pcscd is not running"
[ -n "$worker_id" ] || fail "sealforge-worker-jsign is not running"

pcscd_state="$(docker inspect --format '{{.State.Status}}' "$pcscd_id")"
pcscd_health="$(docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}missing{{end}}' "$pcscd_id")"
[ "$pcscd_state" = running ] || fail "sealforge-pcscd state is $pcscd_state"
[ "$pcscd_health" = healthy ] || fail "sealforge-pcscd health is $pcscd_health"
pass "pcscd sidecar is running and healthy"

[ "$(docker inspect --format '{{.HostConfig.Privileged}}' "$pcscd_id")" = false ] \
    || fail "pcscd sidecar is privileged"
[ "$(docker inspect --format '{{.HostConfig.ReadonlyRootfs}}' "$pcscd_id")" = true ] \
    || fail "pcscd root filesystem is writable"
[ "$(docker inspect --format '{{.HostConfig.NetworkMode}}' "$pcscd_id")" = none ] \
    || fail "pcscd sidecar has network access"
case "$(docker inspect --format '{{json .HostConfig.CapDrop}}' "$pcscd_id")" in
    *ALL*) ;;
    *) fail "pcscd sidecar does not drop ALL capabilities" ;;
esac
case "$(docker inspect --format '{{json .HostConfig.SecurityOpt}}' "$pcscd_id")" in
    *no-new-privileges*) ;;
    *) fail "pcscd sidecar lacks no-new-privileges" ;;
esac
case "$(docker inspect --format '{{json .HostConfig.DeviceCgroupRules}}' "$pcscd_id")" in
    *'c 189:* rwm'*) ;;
    *) fail "pcscd sidecar lacks the USB major 189 cgroup rule" ;;
esac
case "$(docker inspect --format '{{json .HostConfig.Devices}}' "$pcscd_id")" in
    *'/dev/bus/usb'*) ;;
    *) fail "pcscd sidecar does not map /dev/bus/usb" ;;
esac
pass "pcscd is non-privileged, capability-free, network-isolated, and USB-major-scoped"

[ "$(docker inspect --format '{{.HostConfig.Privileged}}' "$worker_id")" = false ] \
    || fail "signing worker is privileged"
[ "$(docker inspect --format '{{.HostConfig.ReadonlyRootfs}}' "$worker_id")" = true ] \
    || fail "signing worker root filesystem is writable"
case "$(docker inspect --format '{{json .HostConfig.Devices}}' "$worker_id")" in
    null|'[]') ;;
    *) fail "signing worker unexpectedly has a device mapping" ;;
esac
case "$(docker inspect --format '{{json .HostConfig.DeviceCgroupRules}}' "$worker_id")" in
    null|'[]') ;;
    *) fail "signing worker unexpectedly has device cgroup rules" ;;
esac
case "$(docker inspect --format '{{json .HostConfig.CapDrop}}' "$worker_id")" in
    *ALL*) ;;
    *) fail "signing worker does not drop ALL capabilities" ;;
esac
worker_uid="$("${compose[@]}" exec -T sealforge-worker-jsign id -u)"
configured_user="$(docker inspect --format '{{.Config.User}}' "$worker_id")"
expected_uid="${configured_user%%:*}"
[[ "$expected_uid" =~ ^[0-9]+$ ]] || fail "worker image user is not numeric: $configured_user"
[ "$expected_uid" != 0 ] || fail "worker image is configured to run as root"
[ "$worker_uid" = "$expected_uid" ] \
    || fail "signing worker UID is $worker_uid, image expects $expected_uid"
pass "signing worker remains non-root (UID $worker_uid), non-privileged, read-only, and capability-free"

"${compose[@]}" exec -T sealforge-pcscd test -S /run/pcscd/pcscd.comm \
    || fail "pcscd socket is absent in the sidecar"
"${compose[@]}" exec -T sealforge-worker-jsign test -S /run/pcscd/pcscd.comm \
    || fail "pcscd socket is absent in the worker"
pass "worker can see the shared PC/SC Unix socket"

libccid_version="$("${compose[@]}" exec -T sealforge-pcscd dpkg-query -W -f='${Version}' libccid 2>/dev/null || true)"
[ -n "$libccid_version" ] || fail "libccid is not installed in the pcscd sidecar image"
pass "libccid is installed ($libccid_version)"

readers_output="$("${compose[@]}" exec -T sealforge-worker-jsign opensc-tool --list-readers 2>&1)" \
    || { printf '%s\n' "$readers_output" >&2; fail "opensc-tool could not query pcscd"; }
printf '%s\n' "PC/SC readers:" "$readers_output"
case "$readers_output" in
    *"No smart card readers found"*|*"No readers found"*|*"0 readers"*)
        fail "pcscd did not discover a CCID reader"
        ;;
esac
pass "worker sees at least one PC/SC reader through the sidecar"

# Resolve the module path the same way the worker does: explicit env
# (Worker__Pkcs11ModulePath / PKCS11_MODULE) first, then the in-image
# default OpenSC module. An unset path is NOT "not configured" — the
# scanner falls back to OpenSC.
module_path="$("${compose[@]}" exec -T sealforge-worker-jsign printenv Worker__Pkcs11ModulePath 2>/dev/null || true)"
[ -n "$module_path" ] || module_path="$("${compose[@]}" exec -T sealforge-worker-jsign printenv PKCS11_MODULE 2>/dev/null || true)"
[ -n "$module_path" ] || module_path="/usr/lib/x86_64-linux-gnu/opensc-pkcs11.so"
"${compose[@]}" exec -T sealforge-worker-jsign test -r "$module_path" \
    || fail "PKCS#11 module is not readable at $module_path"

ldd_output="$("${compose[@]}" exec -T sealforge-worker-jsign ldd "$module_path" 2>&1)" \
    || { printf '%s\n' "$ldd_output" >&2; fail "ldd could not inspect $module_path"; }
case "$ldd_output" in
    *"not found"*)
        printf '%s\n' "$ldd_output" >&2
        fail "PKCS#11 module has unresolved shared-library dependencies"
        ;;
esac
pass "vendor PKCS#11 module is readable and all shared libraries resolve"

slots_output="$("${compose[@]}" exec -T sealforge-worker-jsign pkcs11-tool --module "$module_path" --list-slots 2>&1)" \
    || { printf '%s\n' "$slots_output" >&2; fail "PKCS#11 slot enumeration failed"; }
printf '%s\n' "PKCS#11 slots:" "$slots_output"
case "$slots_output" in
    *"No slots"*|*"No slot"*|*"token not present"*)
        fail "PKCS#11 module did not report a present token"
        ;;
esac
case "$slots_output" in
    *"token label"*|*"token present"*|*"Token info"*) ;;
    *) fail "PKCS#11 output did not contain evidence of a present token" ;;
esac

pass "physical token is visible through the configured PKCS#11 module (no PIN used)"
printf '%s\n' "USB token smoke test passed."
