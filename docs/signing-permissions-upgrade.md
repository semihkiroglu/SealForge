# Upgrading to Signing Permissions

## Important boundary

There is no backward compatibility with the single-certificate model. The new version does not create permissions from old thumbprint selection or infer authority from similar token labels/slots. PIN/private-key data is not migrated. Do not connect the old database and expect automatic success.

The `CertificateSigningPermissions` migration raises **`SEALFORGE_UPGRADE_REQUIRED` before DDL starts** if any of these conditions holds:

- An old signing assignment exists.
- Runtime configuration contains old global token/certificate selection keys (`token.selected_*`, `token.source_lib`, `token.registered_*`, `token.certificate_inventory`), old module-list keys (`PKCS11_EXTRA_LIBS` variants), or other legacy-named setting keys.
- The old job queue contains Created, Queued, Processing, BlockedByTokenState, or AwaitingAdminApproval jobs: pending work without a permission binding.

PostgreSQL rolls back the migration transaction; assignments, inventory, and job history are not silently deleted. The application does not start with incompatible state. Downgrade is unsupported: `Down` raises an explicit error rather than dropping permissions, ownership, or inventory.

## Recommended path: archive the old installation and create a new database

1. Stop new submissions in the old application. Finish running jobs and explicitly cancel pending work. Confirm the Worker has stopped.
2. Back up PostgreSQL using the old version's Admin → Backup & Restore. Export audit/job history separately if needed. PostgreSQL backups exclude artifact volumes and encryption keys: protect artifact, protector/data-protection secret volumes, and required encrypted PIN-store backups separately.
3. Verify the backup can be read and **restored into a separate temporary database**. Do not delete old data volumes or run `docker compose down -v`. Keep old volumes until the retention policy is satisfied.
4. Use distinct Compose project/database/volume names for the new installation. Prepare infrastructure/bootstrap/deployment values from the new `.env.example` instead of copying the old `.env`. Retain existing secrets for old-backup decryption; do not transfer old runtime selection settings.
5. Apply migrations to the new database and complete initial setup. Manage the timestamp URL and additional Linux `.so` discovery paths in Admin → Settings → Signing. Supply module files through a read-only deployment mount.
6. Select the physical identity in Admin → Tokens → Add Token. Tokens requiring a PIN or exposing no public certificates remain selectable. Provision the browser-encrypted PIN first, then use Verify & Save to record the Worker's complete authenticated inventory. There is no default certificate. In Admin → Signing Permissions, explicitly select a certificate from the dropdown for each principal and grant authority.
7. Test explicit permission selection in Web/API. Verify that an API Client can query/download only its own jobs and revoked queued work is not signed. Run physical SafeNet E2E separately.

Restoring the old database into the new installation is not a reset: old signing state triggers the migration guard again. Keep the old version/backup accessible as a separate archive.

## When is an in-place upgrade possible?

Only installations with no old assignments/global token aliases and no pending signing jobs pass migration directly. Users, canonical Settings values, audit, and completed job history are retained; new inventory/permission tables and two runtime settings are added.

Old API jobs did not record API Client ownership, so ownership is not guessed: these jobs cannot be queried/downloaded through the new API and remain in the admin archive. Existing UserId ownership on historical interactive jobs is retained. Historical jobs are not re-signed using newly granted permissions.

No automatic conversion or delete/trim script is provided for databases containing old state. Removing that state in place requires a separate backup/retention plan and explicit operator authorization to delete data; archive + new DB is the safest option.

## Rollback

Do not drop the new tables and start the old application against the same database. Restore the old application image, verified old database backup, and matching secret/artifact backups **into a separate installation**. Do not silently delete permissions/jobs created by the new version; retain the new installation as an archive too.
