#!/usr/bin/env bash
set -Eeuo pipefail
IFS=$'\n\t'

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
VERSION="${SEALFORGE_VERSION:-v1.0.0-beta.4}"
OUTPUT_DIR=""
SIGNING_KEY="${MINISIGN_SECRET_KEY:-}"
ALLOW_DIRTY=false
CHECK_ONLY=false

usage() {
    cat <<'EOF'
Usage: tests/ci/build-release.sh [options]

Options:
  --version VERSION       Release tag/version (default: v1.0.0-beta.4).
  --output-dir DIR       Destination directory (default: ./dist/release).
  --signing-key FILE     Minisign secret key (required for a signed release).
  --allow-dirty          Allow a dirty worktree (local inspection only).
  --check                Build and verify hashes without producing a signature.
  --help                 Show this help.
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) VERSION="$2"; shift 2 ;;
        --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
        --signing-key) SIGNING_KEY="$2"; shift 2 ;;
        --allow-dirty) ALLOW_DIRTY=true; shift ;;
        --check) CHECK_ONLY=true; shift ;;
        --help|-h) usage; exit 0 ;;
        *) printf 'ERROR: unknown option: %s\n' "$1" >&2; exit 2 ;;
    esac
done

[[ "$VERSION" =~ ^v[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]] \
    || { printf 'ERROR: invalid release version: %s\n' "$VERSION" >&2; exit 1; }
OUTPUT_DIR="${OUTPUT_DIR:-$ROOT/dist/release}"

if [[ "$ALLOW_DIRTY" != true ]]; then
    [[ -z "$(git -C "$ROOT" status --porcelain --untracked-files=all)" ]] \
        || { printf '%s\n' "ERROR: release build requires a clean git worktree (use --allow-dirty only for local checks)." >&2; exit 1; }
fi

command -v python3 >/dev/null 2>&1 || { printf '%s\n' 'ERROR: python3 is required.' >&2; exit 1; }
if [[ "$CHECK_ONLY" != true ]]; then
    [[ -n "$SIGNING_KEY" && -f "$SIGNING_KEY" ]] \
        || { printf '%s\n' 'ERROR: --signing-key (or MINISIGN_SECRET_KEY) is required for a signed release.' >&2; exit 1; }
    command -v minisign >/dev/null 2>&1 || { printf '%s\n' 'ERROR: minisign is required for a signed release.' >&2; exit 1; }
fi

rm -rf -- "$OUTPUT_DIR"
mkdir -p -- "$OUTPUT_DIR"
work_dir="$(mktemp -d "${TMPDIR:-/tmp}/sealforge-release.XXXXXX")"
trap 'rm -rf "$work_dir"' EXIT

tarball="$OUTPUT_DIR/sealforge-${VERSION}.tar.gz"
manifest="$OUTPUT_DIR/install-manifest.sha256"
signature="$manifest.minisig"

python3 - "$ROOT" "$tarball" "$manifest" "$VERSION" <<'PY'
from __future__ import annotations

import hashlib
import io
import subprocess
import sys
import tarfile
from pathlib import Path

root, tarball_path, manifest_path, version = sys.argv[1:]
root_path = Path(root)
tracked = subprocess.check_output(
    ["git", "-C", root, "ls-files", "-z"], text=False
).split(b"\0")
paths = [
    item.decode("utf-8")
    for item in tracked
    if item and item.decode("utf-8") not in {"install-manifest.sha256", "install-manifest.sha256.minisig"}
]
if not paths:
    raise SystemExit("git worktree contains no tracked files")
if any(Path(path).is_absolute() or ".." in Path(path).parts for path in paths):
    raise SystemExit("tracked path escapes the repository")

buffer = io.BytesIO()
with tarfile.open(fileobj=buffer, mode="w") as archive:
    for relative in sorted(paths):
        source = root_path / relative
        if source.is_symlink():
            raise SystemExit(f"release cannot contain a symlink: {relative}")
        if not source.is_file():
            raise SystemExit(f"tracked release path is not a regular file: {relative}")
        info = archive.gettarinfo(str(source), arcname=relative)
        info.uid = 0
        info.gid = 0
        info.uname = "root"
        info.gname = "root"
        info.mtime = 0
        with source.open("rb") as handle:
            archive.addfile(info, handle)

raw_tar = buffer.getvalue()
import gzip
with open(tarball_path, "wb") as output:
    with gzip.GzipFile(filename="", mode="wb", fileobj=output, mtime=0) as compressed:
        compressed.write(raw_tar)

member_digests = {}
with tarfile.open(fileobj=io.BytesIO(raw_tar), mode="r:") as archive:
    for member in sorted(archive.getmembers(), key=lambda item: item.name):
        if not member.isfile():
            raise SystemExit(f"release tar member is not a regular file: {member.name}")
        data = archive.extractfile(member).read()
        member_digests[member.name] = hashlib.sha256(data).hexdigest()

canonical = hashlib.sha256()
for relative in sorted(member_digests):
    canonical.update(relative.encode("utf-8"))
    canonical.update(b"\0")
    canonical.update(member_digests[relative].encode("ascii"))
    canonical.update(b"\n")
content_digest = canonical.hexdigest()
lines = [
    f"# SealForge {version} release manifest",
    "# Canonical content digest; gzip/tar container bytes may vary by builder runtime.",
    f"{content_digest}  sealforge-{version}.tar.gz",
]
for relative in sorted(member_digests):
    lines.append(f"{member_digests[relative]}  {relative}")
Path(manifest_path).write_text("\n".join(lines) + "\n", encoding="utf-8")
PY

if [[ "$CHECK_ONLY" == true && -f "$ROOT/install-manifest.sha256" ]]; then
    cmp -s "$ROOT/install-manifest.sha256" "$manifest" \
        || { printf '%s\n' 'ERROR: checked-in install-manifest.sha256 differs from the canonical release content manifest.' >&2; exit 1; }
fi

if [[ "$CHECK_ONLY" != true ]]; then
    minisign -S -q -s "$SIGNING_KEY" -x "$signature" -m "$manifest"
    public_key="$(mktemp "${TMPDIR:-/tmp}/sealforge-public.XXXXXX")"
    rm -f -- "$public_key"
    trap 'rm -rf "$work_dir" "$public_key"' EXIT
    minisign -R -s "$SIGNING_KEY" -p "$public_key" >/dev/null
    minisign -V -q -x "$signature" -p "$public_key" -m "$manifest"
fi

cp -- "$ROOT/install.sh" "$OUTPUT_DIR/install.sh"
cp -- "$ROOT/uninstall.sh" "$OUTPUT_DIR/uninstall.sh"
chmod 0755 "$OUTPUT_DIR/install.sh" "$OUTPUT_DIR/uninstall.sh"

printf 'Release artifacts generated in %s\n' "$OUTPUT_DIR"
printf '  %s\n' "$(basename "$tarball")" "$(basename "$manifest")"
if [[ "$CHECK_ONLY" != true ]]; then
    printf '  %s\n' "$(basename "$signature")"
fi
printf '  install.sh\n  uninstall.sh\n'
