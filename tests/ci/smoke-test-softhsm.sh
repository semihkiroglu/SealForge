#!/usr/bin/env bash
# smoke-test-softhsm.sh — SoftHSM signing pipeline E2E smoke test
set -euo pipefail

RED='\033[0;31m'
GREEN='\033[0;32m'
NC='\033[0m'

TEMP_DIR=$(mktemp -d /tmp/softhsm-smoke-XXXXXX)
TOKEN_DIR="$TEMP_DIR/tokens"
ARTIFACT_DIR="$TEMP_DIR/artifacts"
PIN_FILE="$TEMP_DIR/pin.txt"
PKCS11_CFG="$TEMP_DIR/pkcs11.cfg"
CERT_DER="$TEMP_DIR/test-cert.der"
CERT_PEM="$TEMP_DIR/test-cert.pem"
PASS=0
FAIL=0

cleanup() {
    rm -rf "$TEMP_DIR"
}
trap cleanup EXIT

pass() { echo -e "${GREEN}PASS${NC} $1"; PASS=$((PASS + 1)); }
fail() { echo -e "${RED}FAIL${NC} $1 — $2"; FAIL=$((FAIL + 1)); }

mkdir -p "$TOKEN_DIR" "$ARTIFACT_DIR"
echo -n "12345678" > "$PIN_FILE"
chmod 600 "$PIN_FILE"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
SETUP_SH="$REPO_ROOT/tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh"
JSIGN_JAR="${JSIGN_JAR:-/opt/jsign.jar}"

if [ ! -f "$SETUP_SH" ]; then
    echo "ERROR: setup.sh not found at $SETUP_SH"
    exit 1
fi

echo "=== Step 1: Initialize SoftHSM token ==="
eval "$(bash "$SETUP_SH" "$TOKEN_DIR")"
export SOFTHSM2_CONF

SLOT=$(softhsm2-util --show-slots 2>/dev/null | grep -oP 'Slot \K[0-9]+' | head -1)
if [ -z "$SLOT" ]; then
    fail "SoftHSM slot detection" "No slot found"
    exit 1
fi
echo "  SoftHSM slot: $SLOT"
pass "SoftHSM token initialization"

cat > "$PKCS11_CFG" <<EOF
name = SoftHSM
library = /usr/lib/softhsm/libsofthsm2.so
slot = $SLOT
EOF

# Export the cert from the token (DER format) and convert to PEM for osslsigncode
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login --pin "$TOKEN_PIN" \
    --read-object --type cert --label "sealforge-test-cert" --output-file "$CERT_DER" 2>/dev/null
openssl x509 -inform DER -in "$CERT_DER" -outform PEM -out "$CERT_PEM" 2>/dev/null

echo ""
echo "=== Step 2: Create test EXE ==="
DOTNET_PROJ="$TEMP_DIR/TestApp"
mkdir -p "$DOTNET_PROJ"
cat > "$DOTNET_PROJ/TestApp.csproj" <<'CSPROJ'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>
CSPROJ
cat > "$DOTNET_PROJ/Program.cs" <<'CS'
System.Console.WriteLine("SealForge E2E Test");
CS

if dotnet publish "$DOTNET_PROJ/TestApp.csproj" -r win-x64 --self-contained -c Release -o "$ARTIFACT_DIR" --nologo -v q 2>/dev/null; then
    pass "dotnet publish (EXE)"
else
    fail "dotnet publish (EXE)" "Failed to create test EXE"
    exit 1
fi

TEST_EXE="$ARTIFACT_DIR/TestApp.exe"
TEST_DLL="$ARTIFACT_DIR/TestApp.dll"

echo ""
echo "=== Step 3: Sign and verify artifacts ==="

sign_and_verify() {
    local file="$1"
    local type="$2"
    local basename=$(basename "$file")
    if [ ! -f "$file" ]; then
        fail "$type sign" "file not found: $file"
        return
    fi
    if java -jar "$JSIGN_JAR" --keystore "$PKCS11_CFG" --storetype PKCS11 --alias "sealforge-test-cert" --storepass "file:$PIN_FILE" "$file" 2>/dev/null; then
        pass "$type sign ($basename)"
    else
        fail "$type sign ($basename)" "Jsign signing failed"
        return
    fi
    # osslsigncode 2.8+ on Linux requires -CAfile for verify
    if osslsigncode verify -CAfile "$CERT_PEM" "$file" 2>&1 | grep -qE "Message digest algorithm|Signature Index"; then
        pass "$type verify ($basename)"
    else
        fail "$type verify ($basename)" "No signature found"
    fi
}

sign_and_verify "$TEST_EXE" "EXE"
sign_and_verify "$TEST_DLL" "DLL"

echo ""
echo "========================================="
echo -e "Results: ${GREEN}$PASS passed${NC}, ${RED}$FAIL failed${NC}"
echo "========================================="
[ "$FAIL" -gt 0 ] && exit 1
exit 0
