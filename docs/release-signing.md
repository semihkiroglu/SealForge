# Release Signing and Bootstrap Trust

SealForge release verification has two layers:

1. The release manifest is verified with the minisign public key embedded in
   `install.sh` before the installer downloads the release tarball.
2. The standalone bootstrap scripts are verified by the operator against an
   out-of-band trust record before either script is executed.

The embedded key protects the bundle after the bootstrap has started. It cannot
prove that the bootstrap script itself was not replaced together with a
modified embedded key. The out-of-band record closes that bootstrap provenance
gap.

## Required out-of-band trust record

For every release, the release operator publishes the following values through
a channel separate from the GitHub repository and GitHub Release assets (for
example, the organization's protected release register or password-manager
record):

- SHA-256 of `install.sh`.
- SHA-256 of `uninstall.sh`.
- Minisign public-key fingerprint and the complete public key.
- Release tag and the commit SHA verified as an ancestor of `origin/main`.

The GitHub Release page must not be the only copy of these values. The record
is published before the release assets are announced, and the operator keeps a
copy of the previous record for rollback and incident investigation.

## Bootstrap verification

After downloading the scripts from the authenticated release flow, compare the
local bytes with the externally published record before running them:

```bash
EXPECTED_INSTALL_SHA256='<value from the protected release register>'
EXPECTED_UNINSTALL_SHA256='<value from the protected release register>'

test "$(sha256sum install.sh | awk '{print $1}')" = "$EXPECTED_INSTALL_SHA256"
test "$(sha256sum uninstall.sh | awk '{print $1}')" = "$EXPECTED_UNINSTALL_SHA256"
chmod 0755 install.sh uninstall.sh
```

Do not replace the values with hashes copied from the same untrusted download
session. If either comparison fails, do not execute the script; preserve the
files and report the mismatch to the release operator.

The installer then independently verifies `install-manifest.sha256` with the
embedded minisign key and validates the canonical release content digest. The
canonical digest covers the sorted release path/SHA-256 content set, so gzip
and tar container bytes may differ between builders without weakening the
file-integrity check.

## Key rotation and revocation

1. Generate a replacement minisign key in an offline operator-controlled
   environment.
2. Record the new public-key fingerprint and complete public key in the
   out-of-band release register. Keep the old fingerprint marked as retiring;
   never silently replace it.
3. Update the embedded public key in `install.sh`, build a release from an
   annotated tag that is an ancestor of `origin/main`, and verify the signed
   manifest with the new key.
4. Publish the new bootstrap checksums and tag/commit binding through the
   separate channel before announcing the release assets.
5. During the overlap window, accept only the explicitly listed old release
   records needed for rollback. Do not accept an unlisted key or a key whose
   fingerprint has been revoked.
6. After migration, mark the old key revoked in the out-of-band register,
   rotate any release automation secret, and record the incident/reason and
   effective time. Never reuse a revoked key.

A suspected bootstrap or signing-key compromise is fail-closed: stop release
publication, revoke the affected fingerprint in the external register, publish
an incident record, and issue a new release with a newly generated key.

## Offline Docker image publication and release register

Docker Hub image publication follows the same separately controlled boundary as
signed release publication. No GitHub workflow builds, logs in, or pushes an
image. The operator uses a controlled machine, after the local verification
suite passes, and keeps the registry credential outside the repository and
GitHub Actions.

The current `v1.0.0-beta.5` image contract supports **linux/arm64 only**. Do
not publish or document `linux/amd64` support until an amd64 manifest has been
built, pushed, and independently verified.

The checked-in installer manifest and the next source release validation flow
target `v1.0.0-beta.6`; the beta.5 references above describe the currently
published production image contract only.

`SEALFORGE_IMAGE_VERSION` must satisfy both official SemVer and Docker tag
grammar because it is interpolated into every image reference above. SemVer
prerelease identifiers may be a lone hyphen (for example, `v1.2.3--`), but
`+build` metadata is rejected because Docker tag grammar does not allow `+`.

```bash
# Authenticate interactively or through the operator's credential helper.
docker login docker.io

VERSION=v1.0.0-beta.5
REPOSITORY=docker.io/semihkiroglu/sealforge

# Build and publish the three components from the clean, verified release tree.
docker buildx build --platform linux/arm64 \
  --file deploy/docker/web/Dockerfile \
  --tag "${REPOSITORY}:web-${VERSION}" --push .
docker buildx build --platform linux/arm64 \
  --file deploy/docker/worker/Dockerfile \
  --tag "${REPOSITORY}:worker-jsign-${VERSION}" --push .
docker buildx build --platform linux/arm64 \
  --file deploy/nginx/Dockerfile \
  --tag "${REPOSITORY}:nginx-${VERSION}" --push .

# Inspect each published image while authenticated. Record the exact index
# digest and the listed linux/arm64 platform in the protected release register.
for component in web worker-jsign nginx; do
  docker buildx imagetools inspect "${REPOSITORY}:${component}-${VERSION}"
done
```

The protected release register must bind the release tag and commit to these
three image index digests, their observed platform set, and the private
registry authentication requirement. Deployment exports those register values
as `SEALFORGE_WEB_IMAGE_DIGEST`, `SEALFORGE_WORKER_IMAGE_DIGEST`, and
`SEALFORGE_NGINX_IMAGE_DIGEST`; `deploy/scripts/verify-production-images.sh`
then verifies the exact digest and linux/arm64 manifest before Compose runs.
The repository deliberately does not contain live registry credentials or
invented digest values.

## Local/offline release publication

> **Version grammar note (R10-F3, accepted):** `build-release.sh` accepts
> strict SemVer tags (`v1.2.3`, `v1.2.3-beta.6`) and rejects malformed ones
> (`v1.2.3.4`, `v1.2.3..x`, `+build` metadata, 128-char overflow). The
> production image preflight (`verify-production-images.sh`) enforces a
> slightly stricter SemVer subset. Known divergences are edge-case-only
> (`v1.2.3--`, `v1.2.3-alpha.-`, leading-zero prerelease `v1.2.3-01`) and
> both sides fail closed on their own grammars; do not attempt to publish
> such tags. Use plain `vMAJOR.MINOR.PATCH[-prerelease]` tags.

Release signing and publication are deliberately outside GitHub Actions. No
repository workflow receives a signing-key secret, checks out a tag-controlled
release workflow, or publishes signed assets. The operator keeps the minisign
private key and the tag-signing key in an offline or separately controlled
environment.

Before building, import the tag signer's public key into a temporary GPG
home from the protected release register and record its pinned fingerprint:

```bash
export GNUPGHOME="$(mktemp -d)"
chmod 0700 "$GNUPGHOME"
gpg --import /path/to/protected/tag-signer-public-key.asc
TAG_SIGNER_FINGERPRINT='<full fingerprint from the protected release register>'
git fetch --tags origin
```

The release tag must be an annotated, signed tag whose commit is exactly
the current HEAD of the clean checkout (`build-release.sh` rejects stale
tags whose commit is not HEAD, so the tag is always created on the exact
tree being released). `build-release.sh` hard-fails if the tag is missing,
lightweight, unsigned, pointing at a non-HEAD commit, or signed by any
fingerprint other than the pinned fingerprint. Build and sign locally; the
private key path is never committed or placed in a GitHub secret:

```bash
bash tests/ci/build-release.sh \
  --version v1.0.0-beta.6 \
  --signing-key /path/to/offline/sealforge-minisign.key \
  --tag-signer-fingerprint "$TAG_SIGNER_FINGERPRINT" \
  --output-dir ./dist/release
```

The command also hard-fails unless the generated minisign public key matches
the public key pinned in `install.sh`. Review the output asset list and
checksums, then publish the five generated assets from the controlled release
machine:

- `install.sh`
- `uninstall.sh`
- `install-manifest.sha256`
- `install-manifest.sha256.minisig`
- `sealforge-v1.0.0-beta.6.tar.gz`

Use the GitHub Release UI or `gh release create` only from that controlled
machine, after the local build and full test suite pass. Verify the published
assets with the same public key and retain the release register entry for
rollback. Never copy the private key into the repository, CI variables, shell
history, command arguments, or release assets.

The installer accepts only the canonical manifest v2 format. Its digest binds
path, file type, normalized mode, and content SHA-256; extraction is followed
by explicit mode normalization and a signed path/mode allowlist check. This
prevents a tarball with altered mode metadata from changing Compose or script
semantics.
