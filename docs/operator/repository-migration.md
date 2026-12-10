# Repository migration checklist

Use this checklist when moving the public source repository to its final
GitHub organization. Keep signing material offline; never add a private key,
minisign secret or registry credential to repository settings or workflows.

## Before the move

- Confirm the current `main` CI run is green:
  `gh run list --repo <owner>/SealForge --workflow test.yml --limit 1`.
- Confirm `tests/ci/build-release.sh --version v1.0.0 --check` passes on a
  clean worktree.
- Export a repository archive and keep the current remote available until the
  first post-move release passes.
- Record the current default branch, branch-protection rules, collaborators and
  release assets.

## Transfer

1. Transfer or recreate the repository under the target organization.
2. Update local remotes and push `main`; do not rewrite published history.
3. Set the default branch to `main` and enable:
   - Actions with read-only default token permissions,
   - branch protection or rulesets for `main`,
   - secret scanning and private vulnerability reporting,
   - the organization-level release environment.
4. Confirm the test workflow runs from the new repository:
   `gh workflow run test.yml --repo <target-owner>/sealforge --ref main`.

## Release configuration

- Change the production defaults in:
  - `scripts/bootstrap.sh` (`REPOSITORY`),
  - `tui/sealforge-tui.sh` (`RELEASE_REPOSITORY`).
  Keep `SEALFORGE_RELEASE_REPOSITORY` as the staging override.
- Replace the embedded release public key only through a reviewed commit; the
  matching private key stays on the offline release machine.
- Update release URLs, Docker Hub metadata, website links and documentation
  references from the staging owner to the target organization.
- Point `getsealforge.com/install` and the Pages deployment at the target
  repository's `bootstrap.sh`.
- Verify the Docker Hub repositories (`sealforge/web`,
  `sealforge/worker-jsign`) and protected release register remain under
  operator control.

## Validation after the move

Run from the new repository checkout:

```bash
dotnet test
dotnet build -c Release -warnaserror
bash tests/ci/build-release.sh --version v1.0.0 --check
bash tests/ci/verify-bootstrap-contracts.sh
bash tests/ci/verify-tui-contracts.sh
gh run watch --repo <target-owner>/sealforge --exit-status
```

Then perform the normal offline release procedure from
`docs/operator/release-signing.md` and install one release through the public
bootstrap URL. Confirm `/login` and `/health`, and keep the previous repository
remote as a rollback path until the first release and a restore test pass.
