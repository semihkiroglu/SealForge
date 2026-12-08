#!/usr/bin/env bash
set -euo pipefail

# Physical USB security-token smoke test.
#
# This script never asks for or prints the token PIN. It verifies the host USB
# attachment, Compose hardening, the pcscd Unix socket, CCID reader discovery,
# configured PKCS#11 module dependencies, and token-slot enumeration.
#
# Start the stack first; see docs/operator/deployment-docker-compose.md.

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

advisory() {
    printf 'ADVISORY: %s\n' "$1"
    exit 2
}

pass() {
    printf 'PASS: %s\n' "$1"
}

command -v docker >/dev/null 2>&1 || fail "docker CLI is not installed"
docker info >/dev/null 2>&1 || fail "Docker Engine is not reachable"
"${compose[@]}" config --quiet || fail "effective Compose configuration is invalid"

usb_device_root="${SEALFORGE_USB_DEVICE_ROOT:-/dev/bus/usb}"
[ -d "$usb_device_root" ] || advisory "$usb_device_root is absent; no physical token is attached"
usb_node="$(find "$usb_device_root" -type c -print -quit 2>/dev/null || true)"
[ -n "$usb_node" ] || advisory "$usb_device_root contains no character devices; no physical token is attached"
pass "host USB character-device tree is present ($usb_node)"

if command -v lsusb >/dev/null 2>&1; then
    printf '%s\n' "Host USB inventory:"
    lsusb || true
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

readers_rc=0
readers_output="$("${compose[@]}" exec -T sealforge-worker-jsign /app/SealForge.Worker.Jsign --pcsc-reachability-child /run/pcscd/pcscd.comm 2>&1)" || readers_rc=$?
printf '%s\n' "PC/SC readers:" "$readers_output"
readers_lower="${readers_output,,}"
case "$readers_lower" in
    *"readers=0"*)
        advisory "pcscd has no CCID reader; no physical token is attached"
        ;;
esac
(( readers_rc == 0 )) || { printf '%s\n' "$readers_output" >&2; fail "worker could not query pcscd"; }
pass "worker sees at least one PC/SC reader through the sidecar"

# Resolve the module path the same way the worker does: the enrolled token's
# source library (PostgreSQL) or the Admin UI "pkcs11.modules" runtime setting.
# There is no bundled module fallback; an unset path is not configured.
runtime_setting() { # runtime_setting <key> — read a runtime_configuration value
    "${compose[@]}" exec -T postgres psql -U "${POSTGRES_USER:-postgres}" -d sealforge -tAc \
        "SELECT \"Value\" FROM runtime_configuration WHERE \"Key\" = '$1' LIMIT 1" 2>/dev/null \
        | tr -d '\r' | head -n 1 || true
}
module_path="$("${compose[@]}" exec -T postgres psql -U "${POSTGRES_USER:-postgres}" -d sealforge -tAc \
    'SELECT "ModulePath" FROM registered_tokens WHERE "Enabled" = true' 2>/dev/null | tr -d '\r' || true)"
[ -n "$module_path" ] || module_path="$(runtime_setting "pkcs11.modules" | head -n 1)"
[ -n "$module_path" ] || fail "no vendor PKCS#11 module is configured for the worker"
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
pass "PKCS#11 module is readable and all shared libraries resolve"

worker_secret="$("${compose[@]}" exec -T sealforge-worker-jsign sh -c 'cat /run/sealforge-secrets/Worker__InternalApiSecret')"
[ -n "$worker_secret" ] || fail "worker internal API secret is unavailable"
slots_rc=0
slots_output="$(printf '%s\n' "$worker_secret" | "${compose[@]}" exec -T sealforge-worker-jsign sh -c 'IFS= read -r s; curl -fsS -H "X-Sealforge-Internal: $s" http://127.0.0.1:8081/api/v1/token-slots' 2>&1)" || slots_rc=$?
printf '%s\n' "Worker token inventory received."
(( slots_rc == 0 )) || fail "PKCS#11 token inventory request failed"
token_count="$(printf '%s' "$slots_output" | python3 -c 'import json,sys; print(len(json.load(sys.stdin).get("tokens") or []))' 2>/dev/null)" || fail "PKCS#11 token inventory was not valid JSON"
if [ "$token_count" -eq 0 ]; then
    advisory "PKCS#11 module is reachable but no token is present"
else
    pass "physical token is visible through the configured PKCS#11 module (no PIN used)"
fi
printf '%s\n' "USB token smoke test passed."
