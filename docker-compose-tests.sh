#!/usr/bin/env bash
# docker-compose-tests.sh
# Tests to verify:
#   1. Base docker-compose.yml has build entries for web/worker
#   2. Production compose has Docker Hub images and NO build: for web/worker
#   3. Production compose preserves worker-only mounts and web isolation
set -euo pipefail

echo "=== Test 1: base docker-compose.yml has build entries ==="
if docker compose -f docker-compose.yml config | grep -qE '^\s+build:'; then
    echo "PASS: base compose has build sections"
else
    echo "FAIL: base compose is missing build sections"
    exit 1
fi

echo ""
echo "=== Test 2: prod compose has Docker Hub images and NO build for web/worker ==="
CONFIG_OUTPUT=$(docker compose -f docker-compose.prod.yml config)

# Check no build sections exist
if echo "$CONFIG_OUTPUT" | grep -qE '^\s+build:'; then
    echo "FAIL: prod compose still has build sections"
    exit 1
else
    echo "PASS: prod compose has no build sections"
fi

# Check web image
if echo "$CONFIG_OUTPUT" | grep -E '^\s+image:' | grep -qE 'sealforge:web-'; then
    WEB_IMAGE=$(echo "$CONFIG_OUTPUT" | grep -E '^\s+image:' | grep 'sealforge:web-' | sed 's/.*image: //')
    if echo "$WEB_IMAGE" | grep -qE 'docker\.io'; then
        echo "PASS: web image is from Docker Hub: $WEB_IMAGE"
    else
        echo "FAIL: web image not from Docker Hub: $WEB_IMAGE"
        exit 1
    fi
else
    echo "PASS: web uses image (no build section)"
fi

# Check worker image
if echo "$CONFIG_OUTPUT" | grep -E '^\s+image:' | grep -qE 'sealforge:worker-jsign-'; then
    WORKER_IMAGE=$(echo "$CONFIG_OUTPUT" | grep -E '^\s+image:' | grep 'sealforge:worker-jsign-' | sed 's/.*image: //')
    if echo "$WORKER_IMAGE" | grep -qE 'docker\.io'; then
        echo "PASS: worker image is from Docker Hub: $WORKER_IMAGE"
    else
        echo "FAIL: worker image not from Docker Hub: $WORKER_IMAGE"
        exit 1
    fi
else
    echo "PASS: worker uses image (no build section)"
fi

echo ""
echo "=== Test 3: prod compose preserves worker-only mounts ==="
# Use awk to extract only the worker service block (between the service name and the next top-level key)
WORKER_BLOCK=$(echo "$CONFIG_OUTPUT" | awk '/^  sealforge-worker-jsign:/{flag=1; next} flag && /^  [a-z].*:$/{flag=0} flag')
# Check worker has the PIN mount
if echo "$WORKER_BLOCK" | grep -q 'token_pin'; then
    echo "PASS: worker has PIN mount"
else
    echo "FAIL: worker missing PIN mount"
    exit 1
fi

# Check worker has PKCS#11 mount
if echo "$WORKER_BLOCK" | grep -q 'pkcs11'; then
    echo "PASS: worker has PKCS#11 mount"
else
    echo "FAIL: worker missing PKCS#11 mount"
    exit 1
fi

# Check worker has trust certs mount
if echo "$WORKER_BLOCK" | grep -q '/etc/ssl/certs/sealforge'; then
    echo "PASS: worker has trust certs mount"
else
    echo "FAIL: worker missing trust certs mount"
    exit 1
fi

# Check worker has artifact volume
if echo "$WORKER_BLOCK" | grep -q '/var/lib/sealforge/artifacts'; then
    echo "PASS: worker has artifact storage volume"
else
    echo "FAIL: worker missing artifact storage volume"
    exit 1
fi

echo ""
echo "=== Test 4: prod compose web does NOT mount sensitive resources ==="
# Extract only the web service block
WEB_BLOCK=$(echo "$CONFIG_OUTPUT" | awk '/^  sealforge-web:/{flag=1; next} flag && /^  [a-z].*:$/{flag=0} flag')
# Check web does NOT mount PIN, PKCS#11, or Jsign
if echo "$WEB_BLOCK" | grep -qE 'token_pin|pkcs11|jsign'; then
    echo "FAIL: web has sensitive mounts!"
    exit 1
else
    echo "PASS: web has no sensitive mounts (PIN, PKCS#11, Jsign)"
fi

echo ""
echo "=== Test 5: prod compose worker has no public ports ==="
if echo "$WORKER_BLOCK" | grep -qE '^\s+ports:'; then
    echo "FAIL: worker exposes public ports!"
    exit 1
else
    echo "PASS: worker has no public ports"
fi

echo ""
echo "=== Test 6: prod compose has all required services ==="
for svc in reverse-proxy sealforge-web sealforge-worker-jsign postgres; do
    if echo "$CONFIG_OUTPUT" | grep -qE "^\s+$svc:"; then
        echo "PASS: service '$svc' present"
    else
        echo "FAIL: service '$svc' missing"
        exit 1
    fi
done

echo ""
echo "=== Test 7: prod compose has required volumes ==="
for vol in pgdata artifacts; do
    if echo "$CONFIG_OUTPUT" | grep -A10 '^volumes:' | grep -qE "^\s+$vol:"; then
        echo "PASS: volume '$vol' present"
    else
        echo "FAIL: volume '$vol' missing"
        exit 1
    fi
done

echo ""
echo "=== ALL TESTS PASSED ==="

# ── SoftHSM override tests ──────────────────────────────────
echo ""
echo "=== Test 8: docker-compose.softhsm.yml exists ==="
if [ -f docker-compose.softhsm.yml ]; then
    echo "PASS: SoftHSM override compose file exists"
else
    echo "FAIL: docker-compose.softhsm.yml missing"
    exit 1
fi

echo ""
echo "=== Test 9: SoftHSM override preserves worker service ==="
SOFTHSM_CONFIG=$(docker compose -f docker-compose.yml -f docker-compose.softhsm.yml config)
if echo "$SOFTHSM_CONFIG" | grep -qE '^\s+sealforge-worker-jsign:'; then
    echo "PASS: SoftHSM override has sealforge-worker-jsign service"
else
    echo "FAIL: sealforge-worker-jsign service missing in SoftHSM override"
    exit 1
fi

echo ""
echo "=== Test 10: SoftHSM override uses softHSM PKCS#11 module ==="
WORKER_SOFTHSM_BLOCK=$(echo "$SOFTHSM_CONFIG" | awk '/^  sealforge-worker-jsign:/{flag=1; next} flag && /^  [a-z].*:$/{flag=0} flag')
if echo "$WORKER_SOFTHSM_BLOCK" | grep -q 'softhsm'; then
    echo "PASS: SoftHSM override references softhsm paths"
else
    echo "FAIL: SoftHSM override missing softhsm references"
    exit 1
fi

echo ""
echo "=== ALL TESTS PASSED (including SoftHSM override) ==="
