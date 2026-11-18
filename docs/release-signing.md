# Release Signing and Bootstrap Trust

SealForge release verification has two layers:

1. The release manifest is verified with the minisign public key embedded in
   `install.sh` before the installer downloads the release tarball.
2. The standalone bootstrap scripts are verified by the operator against an
   out-of-band trust record before either script is executed.

The embedded key protects the bundle after the bootstrap has started. It cannot
prove that the bootstrap script itself was not replaced together with a
modified embedded key; the out-of-band record closes that bootstrap provenance
gap.

## Required out-of-band trust record

For every release, the release operator publishes the following values through
a channel separate from the GitHub repository and GitHub Release assets (for
example, the organization's protected release register or password-manager
record):

- SHA-256 of `install.sh`.
- SHA-256 of `uninstall.sh`.
- Minisign public-key fingerprint and the complete public key.
- Release tag and the commit SHA it points at exactly (in a signed build the
  tag must point exactly at HEAD).

The GitHub Release page must not be the only copy of these values. The record
is published before the release assets are announced, and the operator keeps a
copy of the previous record for rollback and incident investigation.

## Bootstrap verification

Download the installer first; compare its local bytes with the values in the
protected release register, and run it only after the comparison passes.
Running the script straight from a pipe (`curl ... | bash`) skips this check.
For scripts downloaded from the authenticated release flow, the comparison is:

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
embedded minisign key and checks the canonical release content digest. In
canonical manifest v2, the archive digest is computed from the sorted
`path\0type\0mode\0sha256\n` sequence of the file (`f`) and directory (`d`)
records in the archive. The `a` line of the manifest holds this digest; the
minisign signature protects the entire manifest. Path, entry type, normalized
mode, and content SHA-256 are therefore bound together. This is why gzip and
tar container bytes may differ between builders (`build-release.sh` generates
deterministically with gzip `mtime=0`) but the file-integrity check is not
weakened.

## Key rotation and revocation

1. Generate the replacement minisign key in an offline environment controlled
   by the operator.
2. Record the new public-key fingerprint and the complete public key in the
   out-of-band release register. Mark the old fingerprint as retiring; never
   replace it silently.
3. Update the embedded public key in `install.sh`; build the release from an
   annotated tag that points exactly at HEAD and is GPG-signed with the pinned
   operator fingerprint, and verify the signed manifest with the new key.
4. Publish the new bootstrap checksums and the tag/commit binding through the
   separate channel before the release assets are announced.
5. During the transition window, accept only the explicitly listed old release
   records needed for rollback. Do not accept an unlisted key or a key whose
   fingerprint has been revoked.
6. After the transition, mark the old key revoked in the out-of-band register,
   rotate the associated release-automation secret, and record the incident
   reason and effective time. Never reuse a revoked key.

A suspected bootstrap or signing-key compromise is fail-closed: stop release
publication, revoke the affected fingerprint in the external register, publish
an incident record, and issue a new release with a newly generated key.

## Offline Docker image publication and release register

Docker Hub image publication follows the same separately controlled boundary
as signed release publication. The image publish workflow only notifies; it
does not log in to a registry or publish images. The test workflow builds local
images for validation; it does not push those images to a registry. After the
local verification package passes, the operator works on a controlled machine
and keeps the registry credential separate from the repository and GitHub
Actions.

The target image platforms are **linux/amd64 (primary)** and **linux/arm64
(alternative)**. A public release must publish both platforms in one image
index. The preflight is host-aware and fails closed when the selected manifest
does not publish the host platform.

The release tag and the image digests are read from the protected release
register, not from this document; `docker-compose.prod.yml` requires
`SEALFORGE_IMAGE_VERSION` together with the `sha256:` digest for every image
and does not accept a tag-only reference. `deploy/scripts/verify-production-images.sh`
requires `SEALFORGE_IMAGE_VERSION` explicitly and has no in-source version
default, so an unset value fails instead of silently selecting an old release.
Read the version and digests to publish from the protected release register;
the `<current-release-tag>` placeholder in this document is the current release
tag in the register.

Images are published as three independent public repositories:
`docker.io/sealforge/web`, `docker.io/sealforge/worker-jsign`, and
`docker.io/sealforge/nginx`. A prerelease tag such as
`vMAJOR.MINOR.PATCH-beta.N` must never update the `latest` tag. Only a stable
`vMAJOR.MINOR.PATCH` release may move `latest`; production deployments never
use `latest` and always pin tag + digest.

`SEALFORGE_IMAGE_VERSION` must satisfy both official SemVer and Docker tag
grammar, because it is interpolated into every image reference in this section.
A SemVer prerelease identifier may be a single hyphen (for example, `v1.2.3--`),
but `+build` metadata is rejected because Docker tag grammar does not accept
`+`. The rule is shared by two scripts: `tests/ci/version-grammar.sh`.

Export `VERSION` with the verified release tag from the protected release
register; the commands below only read that exported value:

```bash
# Authenticate interactively or through the operator's credential helper.
docker login docker.io

REPOSITORY=docker.io/sealforge

# Publish both release platforms in one index. linux/amd64 is the primary
# target; arm64 is the alternative. Do not narrow this list for a public
# release: a first public release must publish both platforms.
PLATFORMS="${PLATFORMS:-linux/amd64,linux/arm64}"

# Build and publish the three components from the clean, verified release tree.
docker buildx build --platform "$PLATFORMS" \
  --file deploy/docker/web/Dockerfile \
  --tag "${REPOSITORY}/web:${VERSION}" --push .
docker buildx build --platform "$PLATFORMS" \
  --file deploy/docker/worker/Dockerfile \
  --tag "${REPOSITORY}/worker-jsign:${VERSION}" --push .
docker buildx build --platform "$PLATFORMS" \
  --file deploy/nginx/Dockerfile \
  --tag "${REPOSITORY}/nginx:${VERSION}" --push .

# While authenticated, inspect every published image. Record the exact index
# digest and the observed platform set in the protected release register.
for component in web worker-jsign nginx; do
  docker buildx imagetools inspect "${REPOSITORY}/${component}:${VERSION}"
done
```

The protected release register binds the release tag and commit to these three
image index digests and the observed platform set. Deployment exports those
register values as `SEALFORGE_WEB_IMAGE_DIGEST`,
`SEALFORGE_WORKER_IMAGE_DIGEST`, and `SEALFORGE_NGINX_IMAGE_DIGEST`;
`deploy/scripts/verify-production-images.sh` verifies the exact digest and the
host platform (`linux/amd64` or `linux/arm64`) before Compose runs (attestation
`unknown/unknown` entries are not counted as a platform). The repositories are
public, so pulls do not require a registry credential. The repository
deliberately contains no live registry credential or invented digest value.

## Local/offline release publication

Release signing and publication are deliberately outside GitHub Actions. No
repository workflow receives a signing-key secret, checks out a tag-controlled
release workflow, or publishes signed assets; `release.yml` and
`docker-hub-publish.yml` are secret-free notification workflows that run only
with `workflow_dispatch` + `contents: read`. The operator keeps the minisign
private key and the tag-signing key in an offline or separately controlled
environment.

Before building, import the tag signer's public key from the protected release
register into a temporary GPG home and record the pinned fingerprint:

```bash
export GNUPGHOME="$(mktemp -d)"
chmod 0700 "$GNUPGHOME"
gpg --import /path/to/protected/tag-signer-public-key.asc
TAG_SIGNER_FINGERPRINT='<full fingerprint from the protected release register>'
git fetch --tags origin
```

The release tag must point exactly at HEAD (the checked-out commit); stale tags
that point at an ancestor are rejected. `tests/ci/build-release.sh` hard-fails
if the tag is missing, lightweight, unsigned, or signed by any fingerprint
other than the pinned fingerprint. A signed build also requires a clean
worktree; index entries carrying the `assume-unchanged`/`skip-worktree` flags
are rejected. Building and signing happen locally; `--signing-key` takes only
the **path** to the private key file:

```bash
bash tests/ci/build-release.sh \
  --version "$VERSION" \
  --signing-key /path/to/offline/sealforge-minisign.key \
  --tag-signer-fingerprint "$TAG_SIGNER_FINGERPRINT" \
  --output-dir ./dist/release
```

The private key itself (the material) is never copied into the repository, CI
variables, shell history, or release assets; on the command line only the file
path appears. In signed mode the command also compares the generated minisign
public key with the public key pinned inside `install.sh` and fails on a
mismatch.

Take the tag in the `--version <current-release-tag>` template from the
protected release register and assign it to the `VERSION` variable; do not run
the placeholder as-is. The source-drift check is a separate mode from the
signed release flow:

```bash
bash tests/ci/build-release.sh --version "$VERSION" --check --output-dir ./dist/check
```

This command builds an unsigned source tarball and canonical manifest. The
repository carries no `install-manifest.sha256` between releases: release
preparation runs this command first, commits the generated manifest, and only
then creates the signed tag. If a manifest is tracked at HEAD it must be a
regular blob and must match the generated manifest byte for byte, otherwise the
build fails. `--check` skips tag verification, minisign signing, and the
embedded-key pin comparison; it is therefore not signed-release evidence, only
a source/manifest drift check. A signed build always requires the canonical
manifest to be tracked at HEAD and to match the generated content.
`--allow-dirty` is for local inspection only; it is forbidden in a signed
build. `--version` must be given explicitly in every mode; the version is never
guessed.

Review the output asset list and checksums; then publish the five assets from
the controlled release machine:

- `install.sh`
- `uninstall.sh`
- `install-manifest.sha256`
- `install-manifest.sha256.minisig`
- `sealforge-<current-release-tag>.tar.gz`

Use the GitHub Release UI or `gh release create` only from that controlled
machine, after the local build and the full test suite pass. Verify the
published assets with the same public key and retain the release register
record for rollback. Never copy private key material into the repository, CI
variables, command-line arguments (other than the file path), shell history, or
release assets.

The installer accepts only the canonical manifest v2 format (`digest  mode  type  path`
lines; separated by two spaces). The digest binds path + entry type + normalized
mode + content SHA-256; after extraction, explicit mode normalization and a
signed path/mode allowlist check are performed. This prevents a tarball
carrying altered mode metadata from changing Compose or script semantics.
