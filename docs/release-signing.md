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

## Release workflow boundary

`.github/workflows/release.yml` runs only for pushed `v*.*.*` tags. It rejects
lightweight tags and rejects any tag whose commit is not an ancestor of
`origin/main` before materializing `MINISIGN_SECRET_KEY`. Repository tag
protection for `v*` and signed annotated tags remain required operator-side
controls; the workflow's ancestry check is not a substitute for those rules.
