#!/usr/bin/env bash
# jsign-wrapper.sh — Jsign wrapper for CI and test environments
set -euo pipefail
JSIGN_JAR="${JSIGN_JAR:-/opt/jsign.jar}"
exec java -jar "$JSIGN_JAR" "$@"
