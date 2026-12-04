# Host-only system backup and recovery

SealForge is still in development. Replace the Admin page, the initial setup
upload, and the HTTP backup/restore endpoints in one change. Do not ship a
compatibility path for old database-only backups or keep plaintext `.env`
exports. The first-admin and admin-account recovery flows are unchanged.

## Approaches

Browser access to the host would require a new privileged service. A cold
copy of the PostgreSQL volume would couple recovery to the original database
image and platform. Use the existing privileged Linux TUI with a logical
PostgreSQL dump and a single encrypted archive instead. Both installation
recovery and replacement of an existing deployment use the same restore code.

## Boundaries

- Support the installer-managed, single-host Docker Compose layout, standard
  local volumes and the same Compose recipe. Do not introduce a Docker socket
  mount, an HTTP upload, online backup, or untrusted code execution.
- Back up the database, persistent application volumes, and explicit
  deployment inputs. Recreate derived volumes from their inputs. Leave
  hardware, host OS, and volatile PIN/key material outside the package.
- Pause writers during capture. Restore to a new project, not over existing
  volumes. Authenticate the package and validate the target before cutover.
  Prepare and check the candidate before publishing it; retain the old
  directory and volumes for recovery. Never run both signing workers together.
- Reuse verified installer code and release images, not scripts or Compose
  definitions supplied by the backup. Treat the package as privileged data.

## Implementation and checks

- Add archive validation, versioning, encryption and synthetic fixture tests.
- Add `Create`, `Verify` and `Restore` to TUI management and `Install from
  backup` to first-run installation. Verify cancellation and rollback.
- Remove Web surfaces, unused backing code, settings and fixtures. Verify
  removed routes, retained setup, and compile/test the full change.
- Exercise recovery using a separate Docker project and synthetic data only.
  Do not use the project's development database or deploy.
