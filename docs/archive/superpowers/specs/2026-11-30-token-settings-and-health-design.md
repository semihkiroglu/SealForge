# Token-Owned Settings and Health

Status: approved to implement, with pre-release data-model cleanup and Edit PIN design. Base: `c4380b7726f37d56e3abbb95d031cd95e67bda39`. Applying the migration to the VM database still requires separate approval.

## Goal

Manage the timestamp authority (TSA) URL and encrypted PIN persistence on the token's Add and Edit flows. Leave module discovery configuration in a dedicated Runtime Settings category. Show TSA reachability on Token Health and remove two standalone cards for a balanced layout.

## Current behavior

- Runtime Settings `Index.razor` owns both fields and writes both keys in its general save loop. Tokens `Index.razor` writes `token.pin_persist` before successful enrollment and only displays the TSA URL.
- `AdminTokenConfigurationService` enrolls and retires the sole enabled `RegisteredToken`. `RegisteredTokenConfiguration` enforces the one-active-token invariant with a filtered unique index.
- `WorkerTokenConfigurationResolver` reads `signing.timestamp_url` independently of the active registration. `EncryptedPinStore` reads `token.pin_persist` and manages the Worker-only key and encrypted blob.
- `WorkerTokenHealthCheck` already includes `timestampUrl` and `timestampReachable` in `token-health`, and degrades that entry when an enrolled token's TSA is missing or unreachable. Health `Index.razor` also shows a separate TSA card with its own red status override and summary count.
- `HardwareTokenStatusProbe` checks HTTP reachability using a bounded HEAD request. Reachable does not prove that an RFC 3161 response is valid; the signing and verification pipeline enforces that separately.

## Approaches

1. **Selected: store the settings on `RegisteredToken`.** One source makes ownership explicit and removes global fallback before release. V1 still permits only one enabled registration. A forward migration copies existing settings to an enabled registration, then removes the two obsolete keys. Never rewrite applied migration history.
2. **Own the settings in the V1 lifecycle but keep global backing keys.** Avoids a schema rollout but leaves indirect ownership and legacy paths. Superseded by the pre-release cleanup decision.
3. **Move the controls only.** Leaves settings writable or effective outside the token lifecycle and leaves the failed-enrollment partial write. Rejected.

## Implementation plan

## Global constraints

- No manual test runs, live database queries, migration application, token login, PIN experiments, tag or release. Compile and inspect the diff. Keep current signing authorization, key checks and mandatory timestamp verification.
- Keep migration and product changes local until reviewed. Coordinate Web/Worker rollout only after explicit authorization to apply the schema migration on the VM. Do not reset data or volumes.
- No plaintext PIN outside browser/Worker lease boundaries. No audit or log leaks from PIN, keys or secret-bearing URL values. No new compatibility keys, defaults, aliases or OS fallback.

### Task 1: Persist operational settings on the token

Files: `RegisteredToken.cs`, `TokenConfigurations.cs`, a new migration and `SealForgeDbContextModelSnapshot.cs`.

- Add `TimestampUrl` (required string, blank default, maximum 2048) and `PinPersist` (false default). Keep existing hardware identity and unique-active-token constraints. Add a domain method to set the pair; do not change the existing constructor call sites.
- A forward EF migration adds the columns, copies existing valid values only onto an already-enabled token, then removes only `signing.timestamp_url` and `token.pin_persist` from the runtime table. No active token means no adopted settings. Do not invent a default TSA. Provide a downgrade that restores the active settings to the old keys before dropping the columns; retired/orphan policy is not restored. Do not apply the migration.
- Check: build Domain/Infrastructure and inspect the model snapshot and generated migration metadata. Legacy readers temporarily remain until their task; never deploy an intermediate state.

### Task 2: Establish the token mutation boundary

Files: `ITokenConfigurationService.cs`, `AdminTokenConfigurationService.cs`, immediate Tokens page call sites, and the directly affected test doubles. Leave visual styling to Task 4.

- Make the existing token service the write boundary. `RegisteredToken` owns the two values and the active registration read returns both. Do not introduce a second source or a public compatibility alias.
- Pass the configured URL, persistence choice and browser-encrypted PIN to enrollment; use the expected active registration ID for Edit, Remove and Replace PIN. Keep Worker access behind the existing internal client. Keep only an explicit Replace PIN action in Edit, distinct from saving settings.
- Use a small `TokenOperationalSettings` value (`TimestampUrl`, `PinPersist`). For Edit compare the original pair as well as the registration ID before applying the new pair; reject a concurrent stale edit. Keep actual per-token URL and pin material out of audit metadata; configuration and change indicators suffice.
- On Add, validate the TSA input before provisioning. Keep the worker's authenticated inventory check. Commit the registration, both settings and their audit in one database transaction only after the inventory succeeds. Do not use independent `SetValueAsync` calls that commit before registration. Discard failed attempts without changing the saved policy; Worker PIN cleanup must not erase material from a different attempt.
- On Edit, validate against the expected active registration ID and recheck fresh MFA at the service boundary. Reject stale edits after removal/replacement. Save both settings and audit atomically. This does not require PIN entry or a native login.
- On Remove, retire the requested registration. Keep historical settings, certificates, permissions and audit on the retired row, but never use them for a new token. Keep Worker zeroization and report a cleanup failure honestly. Serialize token mutations so Add, Remove and PIN replacement cannot race each other's PIN write or zeroization.
- New registration starts with an empty TSA URL and persistence off. Use existing URL normalization and stage DB changes and audit together. Check that failed or cancelled registration and stale edits do not affect a different registration.

### Task 3: Resolve Worker settings from token records

Files: `WorkerTokenConfigurationResolver.cs`, `EncryptedPinStore.cs`, `HardwareTokenStatusProbe.cs`.

- Resolve Health TSA from the active registration and carry signing TSA on the authorized `SigningTarget` assembled from its registered token. Signing must not take TSA from mutable health options or any fallback. Do not probe an orphan value or apply a new token's policy to a retired target. Keep the existing signing permission checks, timestamp enforcement, verification, timeout and secret volume.
- Treat confirmed absence of a registration differently from a failed database read. Enrollment can provision a fresh encrypted PIN using a bootstrap key before the registration exists. Enable or disable persistence for the accepted registration through the existing store; never erase persisted key material solely because a read failed. Show an unapplied or unverified policy separately from the desired value if the Worker cannot acknowledge it. Do not require a new PIN merely to change the policy.
- Update module and TSA instructions in Worker status messages. Keep the existing readiness reason codes and internal API authorization. Check: compile Worker and verify there are no runtime-key reads for these settings.

### Task 4: Complete Add and Edit UX

Files: `Components/Pages/Admin/Tokens/Index.razor` and minimal shared token form markup if useful.

- **Add Token:** Step 2 shows the required PKCS#11 PIN, persistence switch and TSA URL. Step 3 reviews the chosen settings. Keep browser-only plaintext handling and reserve the native PIN check for MFA-authorized Save. Blank TSA is allowed for enrollment but explicitly blocks signing. Unreachable TSA does not prevent enrollment or editing; it produces a health warning.
- **Token Details:** Give configuration a clear Edit surface with Add's outlined panels, spacing, input styling, icons and help text. Use the same secure `MudField` password-input presentation for replacement, with a proper accessible label and browser-only value. Separate policy Save/Cancel from the explicit PIN replacement action; leaving PIN blank when editing policy never changes it. Show current/desired persistence accurately and preserve the registration danger zone and key-access tab.
- Bind the Edit save to the opened token ID and captured original/desired settings, including across MFA. Clear drafts on cancel and re-read the record after success. Verify Worker status belongs to that registration before claiming its PIN persistence is applied.
- Use busy/error/success states and fresh-MFA callbacks bound to the same token; keep list loading and the one-token Add restriction. Check: Web compiles, no raw PIN value binding or PIN verification during Edit settings saves.

### Task 5: Remove the legacy settings surface and readers

Files: Runtime Settings `Index.razor`, runtime definitions and snapshot readers, related compile-time call sites and fixtures.

- Replace the Token PIN and mixed Signing categories with one `PKCS#11 Modules` category. Retain module selection, bundled OpenSC, filtering, refresh and raw list. Use `?section=modules` and update the links, including the MFA resume path. Keep unrelated categories unchanged.
- Remove the two old definitions and values from runtime snapshots, their readers (including the retention snapshot fallback), and setup seeding. Keep legacy strings only when required by historical/transition migrations or documentation describing the transition. Check: no production runtime read/write remains for the old keys.

### Task 6: Consolidate Health

Files: `Components/Pages/Admin/Health/Index.razor`, `WorkerTokenHealthCheck.cs`, `HealthWarningService.cs`, `wwwroot/app.css`.

- Delete the standalone TSA card, dialog and special label/color/summary rules. Show TSA state in Token Health and the configured endpoint in Token details. Distinguish no registration, not configured, not reported, unreachable and reachable. A registered token with missing or unreachable TSA is `Warning` unless a stronger independent fault applies. No registration remains neutral for TSA. Never report unknown as healthy.
- Keep a token-scoped admin warning for unavailable or missing TSA, not a separate critical TSA override. Preserve admin notifications, detailed `/health` data, public response shape, and signing readiness `Blocked` when appropriate. Do not introduce an additional reachability probe from Web.
- Remove the standalone **Signing Tools** card. Jsign and verifier readiness are Worker concerns; retain both in Worker details and keep existing checks and critical alerts. Keep PostgreSQL, Worker, Disk, Trust Bundle, Token, and PKCS#11 Modules. Use one grid: three equal columns on desktop, two on tablet, one on mobile. Base the issue summary on the six visible cards and do not count a TSA fault twice.

### Task 7: Align docs and verification

- Delegate scoped implementation to `free-coding` or the requested Luna model. Review the actual diff after each task before assigning dependent work. Update affected source/fixture expectations and current docs without executing test suites.
- Inspect the changes for failed/cancelled Add, stale Edit, retirement/replacement, existing persisted PIN state, TSA status precedence, and removed UI/links. Run `git diff --check` and compile Web and Worker. This is build and static evidence, not end-to-end signing proof.
- Stop before live deploy unless the specific database migration is authorized. After approval and review, push the exact `main` SHA and coordinate Web/Worker: drain active signing leases, preserve backup/rollback options, stop the old Worker before the old keys are removed, and verify Web applies the migration before starting the new Worker. No PostgreSQL, PC/SC or volume recreation. A non-persistent PIN may need re-entry after Worker restart.
- Verify exact SHA, images, `/login`, `/health`, artifacts and read-only PKCS#11 mount. Report automatic CI status without manually starting tests. After the migration, reverting only the images does not restore the old keys; rollback needs an explicitly authorized database downgrade or restore.
