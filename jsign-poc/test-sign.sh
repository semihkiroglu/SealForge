#!/bin/bash
# Jsign eToken 5110 POC - Test signing script
set -euo pipefail

JAVA=java
JSIGN=/opt/jsign.jar
CONFIG=/opt/pkcs11.cfg
WORK=/work/test-files
RESULTS_FILE=/tmp/results.txt

# Colors
GREEN='\033[0;32m'
RED='\033[0;31m'
YELLOW='\033[1;33m'
NC='\033[0m'

echo "========================================"
echo "  Jsign + eToken 5110 POC"
echo "  $(date -Iseconds)"
echo "========================================"

# Step 1: Start pcscd
echo ""
echo "[1/6] Checking pcscd socket..."
if [ -S /run/pcscd/pcscd.comm ]; then
    echo "  Using host pcscd socket"
else
    echo "  ERROR: /run/pcscd/pcscd.comm not found"
    echo "  Mount host /run/pcscd socket or start pcscd on host"
    exit 1
fi

# Step 2: Check token visibility (no PIN)
echo ""
echo "[2/6] Token visibility check..."
pkcs11-tool --module /usr/lib/aarch64-linux-gnu/pkcs11/opensc-pkcs11.so --list-slots 2>&1 || true
if pkcs11-tool --module /usr/lib/aarch64-linux-gnu/pkcs11/opensc-pkcs11.so --list-slots 2>&1 | grep -q "token label"; then
    echo -e "  ${GREEN}TOKEN VISIBLE${NC}"
else
    echo -e "  ${RED}TOKEN NOT VISIBLE${NC}"
    echo "  Check USB device mapping and pcscd status."
    exit 1
fi

# Step 3: List available test files
echo ""
echo "[3/6] Test files..."
mkdir -p "$WORK"
ls -la "$WORK/" 2>&1 || echo "  (empty)"
FILES=$(find "$WORK" -type f \( -name '*.exe' -o -name '*.dll' -o -name '*.msi' -o -name '*.nupkg' \) | sort || true)
if [ -z "$FILES" ]; then
    echo -e "  ${YELLOW}No test files found in $WORK/${NC}"
    echo "  Place .exe, .dll, .msi, .nupkg files in test-files/ before running."
fi

# Step 4: Sign each file (PIN required - will be read from env $PIN)
echo ""
echo "[4/6] Signing files..."
echo "  PIN source: --password-env PIN (env var)"
echo "" > "$RESULTS_FILE"

for f in $FILES; do
    BASENAME=$(basename "$f")
    EXT="${BASENAME##*.}"
    OUTPUT="${f}.signed"
    echo ""
    echo "  --- Signing: $BASENAME ---"

    # Try ETOKEN storetype first, fallback to PKCS11
    set +e
    if java -jar "$JSIGN" \
        --storetype ETOKEN \
        --alias "Certificate 1" \
        --storepass env:PIN \
        --tsaurl "http://timestamp.digicert.com" \
        --tsretries 3 \
        "$f" 2>&1; then
        echo -e "  ${GREEN}ETOKEN: SIGN OK${NC}"
        RESULT="OK (ETOKEN)"
    elif java -jar "$JSIGN" \
        --storetype PKCS11 \
        --keystore "$CONFIG" \
        --alias "Certificate 1" \
        --storepass env:PIN \
        --tsaurl "http://timestamp.digicert.com" \
        --tsretries 3 \
        "$f" 2>&1; then
        echo -e "  ${GREEN}PKCS11: SIGN OK${NC}"
        RESULT="OK (PKCS11)"
    else
        echo -e "  ${RED}SIGN FAILED${NC}"
        RESULT="FAIL"
    fi
    set -e

    echo "$BASENAME | $EXT | $RESULT" >> "$RESULTS_FILE"
done

# Step 5: Verify signed files
echo ""
echo "[5/6] Verifying signatures..."

VERIFY_FILE="/tmp/verify_results.txt"
echo "" > "$VERIFY_FILE"

for f in $FILES; do
    BASENAME=$(basename "$f")
    EXT="${BASENAME##*.}"
    echo ""
    echo "  --- Verify: $BASENAME ---"

    # osslsigncode verification (works for exe, dll, msi)
    if osslsigncode verify -CAfile /work/test-files/GlobalSign_Root_R45.pem "$f" 2>&1 | grep -q "Succeeded"; then
        echo -e "  ${GREEN}Signature verify: OK${NC}"
        VERIFY_STATUS="OK (GlobalSign EV)"
    elif [ "$EXT" = "nupkg" ]; then
        # nupkg is ZIP-based; check if signature embedded via Jsign
        echo "  (osslsigncode doesn't verify .nupkg — checking via signature presence)"
        VERIFY_STATUS="N/A (NuGet)"
    else
        echo -e "  ${RED}Signature verify: FAIL${NC}"
        VERIFY_STATUS="FAIL"
    fi
    echo "${BASENAME} | ${EXT} | ${VERIFY_STATUS}" >> "$VERIFY_FILE"

    # NuGet-specific verify
    if [ "$EXT" = "nupkg" ]; then
        echo "  --- dotnet nuget verify ---"
        if command -v dotnet &>/dev/null; then
            dotnet nuget verify --all "$f" 2>&1 && \
                echo -e "  ${GREEN}NuGet verify: OK${NC}" || \
                echo -e "  ${RED}NuGet verify: FAIL${NC}"
        else
            echo "  (dotnet CLI not installed, skipping)"
        fi
    fi
done

cp "$VERIFY_FILE" "$RESULTS_FILE"

# Step 6: Results table
echo ""
echo "========================================"
echo "  RESULTS"
echo "========================================"
echo "File | Type | Status"
echo "------|------|-------"
cat "$RESULTS_FILE"
echo "========================================"

# Print summary
TOTAL=$(wc -l < "$RESULTS_FILE")
PASS=$(grep -c '\bOK\b' "$RESULTS_FILE" || true)
FAIL=$(grep -c '\bFAIL\b' "$RESULTS_FILE" || true)
echo ""
echo -e "Total: $TOTAL  |  ${GREEN}Pass: $PASS${NC}  |  ${RED}Fail: $FAIL${NC}"
echo ""
echo "=== POC complete ==="
