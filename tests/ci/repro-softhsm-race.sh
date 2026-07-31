#!/usr/bin/env bash
# repro-softhsm-race.sh — SoftHSM race condition reproduction harness
#
# Runs the test suite repeatedly to catch the intermittent CKR_GENERAL_ERROR
# caused by process-wide SOFTHSM2_CONF mutations during parallel xUnit runs.
#
# Usage:
#   ./repro-softhsm-race.sh [OPTIONS]
#
# Options:
#   --mode full|targeted    Test scope (default: full)
#                           full     = all 1260 tests (realistic race surface)
#                           targeted = only SoftHSM/PKCS#11 tests (~21 tests, faster)
#   --runs N                Number of iterations (default: 10)
#   --output-dir DIR        Log output directory (default: ./repro-logs-<timestamp>)
#   --no-build              Skip build (assume already built)
#   --parallel N            Max parallel threads for xUnit (default: 0 = auto)
#   --help                  Show this help
#
# Examples:
#   # Full suite stress, 20 runs
#   ./repro-softhsm-race.sh --mode full --runs 20
#
#   # Targeted SoftHSM stress, 50 rapid runs
#   ./repro-softhsm-race.sh --mode targeted --runs 50
#
#   # Quick targeted run with explicit parallelism
#   ./repro-softhsm-race.sh --mode targeted --runs 10 --parallel 8
#
# Output per run:
#   run-NNN.log               Full console output
#   run-NNN.trx               xUnit TRX report (if available)
#   summary.txt               Tab-separated summary of all runs
#
# Exit code: 0 if all runs passed, 1 if any run failed.

set -euo pipefail

# ── Defaults ──────────────────────────────────────────────
MODE="full"
RUNS=10
TIMESTAMP=$(date +%Y%m%d_%H%M%S)
OUTPUT_DIR="./repro-logs-${TIMESTAMP}"
NO_BUILD=false
PARALLEL=0
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

# ── Parse args ────────────────────────────────────────────
while [[ $# -gt 0 ]]; do
    case "$1" in
        --mode)       MODE="$2"; shift 2 ;;
        --runs)       RUNS="$2"; shift 2 ;;
        --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
        --no-build)   NO_BUILD=true; shift ;;
        --parallel)   PARALLEL="$2"; shift 2 ;;
        --help)
            head -30 "$0" | grep -E '^#|^$' | sed 's/^# \?//'
            exit 0
            ;;
        *) echo "Unknown option: $1"; exit 1 ;;
    esac
done

# ── Validate ──────────────────────────────────────────────
if [[ "$MODE" != "full" && "$MODE" != "targeted" ]]; then
    echo "ERROR: --mode must be 'full' or 'targeted', got '$MODE'"
    exit 1
fi

if ! [[ "$RUNS" =~ ^[0-9]+$ ]] || [[ "$RUNS" -lt 1 ]]; then
    echo "ERROR: --runs must be a positive integer, got '$RUNS'"
    exit 1
fi

# ── Setup output dir ─────────────────────────────────────
mkdir -p "$OUTPUT_DIR"
SUMMARY_FILE="$OUTPUT_DIR/summary.txt"

echo "# SoftHSM Race Repro — $(date)" | tee "$SUMMARY_FILE"
echo "# Mode: $MODE | Runs: $RUNS | Parallel: $PARALLEL" | tee -a "$SUMMARY_FILE"
echo "# Branch: $(git -C "$REPO_ROOT" branch --show-current)" | tee -a "$SUMMARY_FILE"
echo "# Commit: $(git -C "$REPO_ROOT" rev-parse --short HEAD)" | tee -a "$SUMMARY_FILE"
echo "" | tee -a "$SUMMARY_FILE"
echo -e "RUN\tRESULT\tDURATION\tFAILED\tPASSED\tSKIPPED" | tee -a "$SUMMARY_FILE"

# ── Build filter ──────────────────────────────────────────
TEST_FILTER=""
if [[ "$MODE" == "targeted" ]]; then
    TEST_FILTER='--filter "FullyQualifiedName~SoftHsm|FullyQualifiedName~Pkcs11"'
fi

# ── xUnit parallel config ─────────────────────────────────
XUNIT_ARGS=""
if [[ "$PARALLEL" -gt 0 ]]; then
    XUNIT_ARGS="-p:MaxParallelThreads=$PARALLEL"
fi

# ── Build (once) ──────────────────────────────────────────
if [[ "$NO_BUILD" == false ]]; then
    echo ""
    echo "=== Building ==="
    dotnet build "$REPO_ROOT/SealForge.sln" --nologo -v q 2>&1 | tail -5
    if [[ ${PIPESTATUS[0]} -ne 0 ]]; then
        echo "FATAL: Build failed"
        exit 1
    fi
    echo "Build OK"
fi

# ── Check prerequisites (targeted mode) ──────────────────
check_tools() {
    local missing=""
    for tool in softhsm2-util pkcs11-tool openssl java dotnet; do
        command -v "$tool" &>/dev/null || missing="$missing $tool"
    done
    if [[ -n "$missing" ]]; then
        echo "WARNING: Missing tools:$missing — SoftHSM tests will be skipped"
    fi
    if [[ ! -f /opt/jsign.jar ]] && [[ ! -f /tmp/jsign.jar ]]; then
        echo "WARNING: jsign.jar not found — signing tests will be skipped"
    fi
}
check_tools

# ── Run loop ──────────────────────────────────────────────
PASS_COUNT=0
FAIL_COUNT=0
FAILED_RUNS=""

echo ""
echo "=== Starting $RUNS runs ==="
echo ""

for ((i=1; i<=RUNS; i++)); do
    RUN_ID=$(printf "run-%03d" "$i")
    LOG_FILE="$OUTPUT_DIR/${RUN_ID}.log"
    TRX_FILE="$OUTPUT_DIR/${RUN_ID}.trx"

    echo -n "[$i/$RUNS] "

    START_TIME=$(date +%s)

    # Run tests, capture everything
    set +e
    dotnet test "$REPO_ROOT/tests/SealForge.Tests/SealForge.Tests.csproj" \
        --no-build \
        --nologo \
        -v normal \
        $TEST_FILTER \
        $XUNIT_ARGS \
        --logger "trx;LogFileName=$TRX_FILE" \
        > "$LOG_FILE" 2>&1
    EXIT_CODE=$?
    set -e

    END_TIME=$(date +%s)
    DURATION=$((END_TIME - START_TIME))

    # Parse results from log
    FAILED=$(grep -oP 'Failed:\s*\K\d+' "$LOG_FILE" 2>/dev/null || echo "?")
    PASSED=$(grep -oP 'Passed:\s*\K\d+' "$LOG_FILE" 2>/dev/null || echo "?")
    SKIPPED=$(grep -oP 'Skipped:\s*\K\d+' "$LOG_FILE" 2>/dev/null || echo "?")

    if [[ "$EXIT_CODE" -eq 0 ]]; then
        RESULT="PASS"
        PASS_COUNT=$((PASS_COUNT + 1))
        echo -ne "\r[$i/$RUNS] PASS  (${DURATION}s, ${PASSED:-?} passed)"
    else
        RESULT="FAIL"
        FAIL_COUNT=$((FAIL_COUNT + 1))
        FAILED_RUNS="$FAILED_RUNS $RUN_ID"
        echo -ne "\r[$i/$RUNS] FAIL  (${DURATION}s, ${FAILED:-?} failed)"

        # Extract CKR_GENERAL_ERROR if present
        if grep -q "CKR_GENERAL_ERROR" "$LOG_FILE" 2>/dev/null; then
            echo -n " [CKR_GENERAL_ERROR]"
        fi

        # Extract SoftHSM-related errors
        if grep -q "SOFTHSM2_CONF" "$LOG_FILE" 2>/dev/null; then
            echo -n " [SOFTHSM2_CONF]"
        fi
    fi
    echo ""

    # Append to summary
    echo -e "${RUN_ID}\t${RESULT}\t${DURATION}\t${FAILED}\t${PASSED}\t${SKIPPED}" >> "$SUMMARY_FILE"

    # Heartbeat every 5 runs for long sessions
    if [[ $((i % 5)) -eq 0 ]]; then
        echo "  --- checkpoint: $i/$RUNS runs, $PASS_COUNT pass, $FAIL_COUNT fail ---"
    fi
done

# ── Final summary ─────────────────────────────────────────
TOTAL=$((PASS_COUNT + FAIL_COUNT))
FAIL_RATE=$(awk "BEGIN {printf \"%.1f\", ($FAIL_COUNT / $TOTAL) * 100}")

echo ""
echo "========================================="
echo "  REPRO COMPLETE"
echo "========================================="
echo "  Total runs:  $TOTAL"
echo "  Passed:      $PASS_COUNT"
echo "  Failed:      $FAIL_COUNT"
echo "  Fail rate:   ${FAIL_RATE}%"
echo "  Output dir:  $OUTPUT_DIR"
echo "========================================="

if [[ "$FAIL_COUNT" -gt 0 ]]; then
    echo ""
    echo "Failed runs:$FAILED_RUNS"
    echo ""
    echo "To inspect a failed run:"
    echo "  less $OUTPUT_DIR/<run-id>.log"
    echo "  grep CKR_GENERAL_ERROR $OUTPUT_DIR/*.log"
    echo "  grep SOFTHSM2_CONF $OUTPUT_DIR/*.log"
fi

# Append final summary
{
    echo ""
    echo "=== FINAL ==="
    echo "Passed: $PASS_COUNT / $TOTAL"
    echo "Failed: $FAIL_COUNT / $TOTAL"
    echo "Fail rate: ${FAIL_RATE}%"
    echo "Branch: $(git -C "$REPO_ROOT" branch --show-current)"
    echo "Commit: $(git -C "$REPO_ROOT" rev-parse HEAD)"
} >> "$SUMMARY_FILE"

# Exit with failure if any run failed
[[ "$FAIL_COUNT" -eq 0 ]]
