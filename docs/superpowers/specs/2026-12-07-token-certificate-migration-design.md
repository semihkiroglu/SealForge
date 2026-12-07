# Token and Certificate Migration Design

- Date: 2026-12-07
- Status: Implemented and merged; VM deployment validated 2026-12-07
- Scope: V1 single-token deployment

## Intent

Certificate renewal in the next one to three years will usually replace both the
private key and the certificate. A CA may reset the token and write a new key
and certificate, or issue a replacement physical token. Label-based automatic
permission migration is not a safe identity check. The operator must see the old
and new certificates and explicitly map them before signing authority moves.

The same explicit mapping is required when only the certificates on the current
token change.

## Goals

- One **Migrate** entry point on the Tokens page.
- Two explicit paths:
  - move to a new physical token;
  - update the certificates on the current token.
- No database write before the final confirmation.
- No automatic permission transfer by label, thumbprint, or public key.
- Certificate mapping by durable fingerprint and explicit operator choice.
- Include certificates used by disabled permissions so the operator can move
  them now instead of doing manual cleanup later.
- Keep the existing Add Token flow unchanged.
- Swap the active token, certificates, and permission targets atomically in
  PostgreSQL.
- Fail closed when the token, certificate inventory, mapping, or PIN activation
  changes or fails.

## Non-goals

- V2 multi-token runtime.
- A two-slot PIN store. That belongs with multi-token support.
- Automatic permission migration.
- A separate certificate inventory refresh button.
- Draining or pausing in-flight signature jobs.
- Changes to the Add Token wizard or `RegisterAsync`.

## Current State

- `RegisteredToken.Retire()` sets `Enabled = false`; it is a soft delete.
- `registered_tokens` has a unique partial index on `Enabled = true`, so only one
  token can be enabled.
- `TokenCertificate` rows are retired, not deleted. Permissions reference
  `TokenCertificateId`.
- `SigningAssignment.Configure` assigns a new `Revision` on every change.
- `SigningPermissionAuthorizationService` denies retired certificates and
  disabled tokens. An assignment can therefore remain `Enabled = true` while its
  certificate is retired; it is blocked but still visible.
- The worker holds one encrypted PIN blob. The browser encrypts the PIN to the
  worker public key; plaintext never reaches PostgreSQL.
- `RegisterAsync` refuses a second enabled token.
- The existing `Migrate permissions` action maps by exact label from the most
  recent retired registration. It runs only after a separate remove/add flow and
  cannot express an explicit old-to-new choice.
- The existing `Refresh certificate inventory` action retires missing
  certificates immediately and reactivates returned fingerprints.

## Approaches Considered

1. **Keep the label-based migration and add a certificate refresh.** Rejected:
   labels are not identities, and the flow cannot map different keys safely.
2. **Automatic public-key or label matching.** Rejected: a CA renewal normally
   creates a new key, and automatic matching would move authority without an
   explicit operator decision.
3. **One unified migration wizard with explicit mapping (chosen).** The operator
   chooses the source and target, maps certificates, reviews, and commits once.
4. **PIN transition options:**
   - require the new token PIN to equal the current PIN: simplest, but
     restrictive;
   - **prepare, commit, activate (chosen):** the new PIN is validated and staged
     without touching the active blob, the database swap commits, then the
     staged PIN is activated; activation failure leaves the new token blocked and
     retryable;
   - two-slot PIN store: deferred to multi-token support.

## Definitions

- **Known**: a `TokenCertificate` row for the current registration.
- **Found**: a certificate read from the token in the current authenticated
  scan.
- **New**: found, but no known row matches its SHA-256 DER fingerprint.
- **Missing**: known, but not found.
- **Retired**: a historical row with `RetiredAt` set. It cannot sign.
- **Source token**: the currently registered token, shown from PostgreSQL even
  when it is not physically attached.
- **Target token**: the new physical token selected for migration.

## Approved Flow

### Entry

The Tokens page shows a single **Migrate** button when a token is registered.
The old `Migrate permissions` button and the Token Details
`Refresh certificate inventory` button are removed.

The entry dialog asks:

```
Migrate
( ) Move to a new token
( ) Update certificates on the current token
[Cancel] [Continue]
```

- No registered token: no Migrate button.
- Current token not attached: the new-token path remains available; the
  current-token path stops at its first step with a reason.
- If the selected target is physically the current token (same serial and
  manufacturer), continue as the current-token certificate path, not as a token
  replacement.

### Path A: Move to a New Token

1. **Source and target selection**

```
Source (current registered)
  SafeNet eToken 5110  serial 02956272  [attached / not attached]

Target tokens found
  eToken 5110  serial NEW123  [Select]
  YubiKey ...  serial ...     [Select]
[Rescan]
```

- The source token is listed first and cannot be selected as the target.
- Only `Operable` or `PinRequired` tokens are selectable.
- No other token: stop with "Attach the new token and rescan." Do not render an
  empty mapping screen.
- Multiple targets: exactly one must be selected.

2. **PIN and operational settings**

- The migration wizard presents its own PIN and settings step. The Add Token
  flow is not modified.
- Timestamp URL and PIN persistence default to the current token values and can
  be changed.
- The new token PIN is encrypted in the browser.
- The worker reads the complete certificate inventory with that encrypted PIN
  through a transient path. The PIN is used for one session and zeroized; it is
  not stored in the active PIN blob.
- Wrong PIN, unreadable certificate, or empty inventory stops the wizard at this
  step with a reason.

3. **Certificate mapping**

The mapping list contains every certificate of the source token that is
referenced by at least one signing assignment, including assignments that are
currently disabled.

```
Old certificate                       Permissions
  Release 2024  6A3B...               2 enabled (alice, build-client)
      -> [Select replacement on new token]

  Release 2023  C41D...               1 disabled (backup-client)
      -> [Select replacement on new token]  (optional)

  Backup 2024   99AF...               0
      -> retired without replacement

New certificates not selected
  Release 2027  ABCD...  -> added without permissions
```

Rules:

- A target is required for an old certificate with at least one enabled
  assignment.
- A target is optional for an old certificate whose assignments are all
  disabled. The operator can map it now so no manual work is left for later. The
  UI must make this visible; it must not hide disabled-permission certificates.
- If an old certificate is mapped, every assignment on it moves to the selected
  target, enabled and disabled alike.
- If a disabled-only old certificate is not mapped, it is retired and its
  disabled assignments remain on the retired certificate. They stay disabled;
  nothing is silently disabled or re-enabled.
- New certificates without a mapping are stored without permissions.
- A mapping target must be code-signing eligible and pass live private-key
  verification against the target token.
- If two old certificates map to the same target and that would create duplicate
  assignments for the same principal and certificate, block the commit with a
  clear reason.
- Incomplete required mappings disable the final action and show the reason. No
  empty or partially populated screen is shown.

4. **Review and commit**

```
Old token     -> Retired (soft delete)
New token     -> Active
Permissions   -> 3 repointed, revision bumped
Certificates  -> 2 retired, 2 added
[Back] [Migrate]
```

- Fresh MFA is required.
- The server rescans the target token and verifies the expected certificate
  fingerprints and source assignment snapshot.
- One database transaction:
  1. retires the old token and its certificates and saves, freeing the unique
     enabled-token index;
  2. inserts the new token and certificates, repoints assignments, and saves;
  3. commits.
- The old token is not deleted. Its certificates and audit history remain.
- Permission revisions change; in-flight jobs bound to the old revision fail
  closed.
- After the database commit, the prepared new PIN is activated.
- If PIN activation fails, the new token is active but blocked. The pending PIN
  remains available for retry, and the UI reports a recoverable activation
  failure. The old token is already retired.

### Path B: Certificates on the Current Token

1. Scan the current token. If it is not attached, stop with a reason and offer
   the new-token path.
2. Compare known and found certificates:
   - known and found: unchanged;
   - known, previously retired, found again: explicit reactivation choice;
   - known, not found: missing;
   - found, not known: new.
3. Mapping:
   - a missing certificate with at least one enabled assignment requires a
     target;
   - a missing certificate with only disabled assignments may be mapped now or
     retired without a mapping;
   - missing certificates without any assignments are retired;
   - new certificates are added without permissions unless selected as a target;
   - retired certificates that still have enabled assignments are included in
     the mapping list so the operator can repair them now.
4. If there is no change, report "No certificate change detected" and close.
5. Review and commit, fresh MFA:
   - add new certificates;
   - retire missing certificates;
   - repoint mapped assignments and bump revisions;
   - audit.
   No token registration is created or retired.

### Failure States

The wizard stops at the step that cannot continue and shows the reason:

- no second token found;
- selected token disappeared or its identity changed;
- PIN rejected;
- no readable certificate inventory;
- target certificate not eligible or live key verification failed;
- required mapping incomplete;
- duplicate principal/certificate result;
- source registration, certificate set, or assignment snapshot changed;
- database transaction failed;
- PIN activation failed after commit (recoverable, token blocked).

No blank mapping table and no silent disable.

## Backend Design

Add a dedicated migration service rather than extending the Add Token
registration path.

### Preview

- Read the current enabled registration, its certificates (including retired
  rows referenced by assignments), assignment counts, and revisions.
- For the current-token path, scan the current token with the stored PIN and
  produce the known/found diff.
- For the new-token path, read the target token inventory through the transient
  encrypted-PIN endpoint.
- Return source identity, target identity, certificate candidates, permission
  summaries, and a snapshot token (fingerprints, assignment IDs, revisions).

The preview performs no writes.

### Commit

- Require fresh MFA.
- Re-read the source registration and assignments.
- Re-scan the target/current token.
- Compare the new snapshot with the preview snapshot; any change aborts before
  writing.
- Validate every mapping target:
  - certificate DER and fingerprint;
  - code-signing policy;
  - live private-key verification with the target token identity;
  - no duplicate principal/certificate assignment.
- Execute the transaction ordering described above.
- Audit the result.
- Activate the prepared PIN for a new token.

### Transient PIN Inventory

Add a worker endpoint that accepts:

- the selected token identity;
- an encrypted PIN blob;
- the request context.

The worker decrypts the blob with its private key, uses the PIN for one
PKCS#11 session, reads the complete certificate inventory, and zeroizes the
plaintext. It must not write the active PIN blob, must not change PIN
persistence, and must not log the PIN. This endpoint exists for migration
preview; the Add Token flow keeps using its existing stored-PIN path.

### PIN Transition (Option B)

1. **Prepare**: validate the encrypted PIN, decrypt it in memory, verify it
   against the target token, and stage it as a pending blob without changing the
   active blob.
2. **Database commit**: retire the old token, activate the new registration,
   repoint permissions.
3. **Activate**: atomically publish the pending PIN and apply the new token's PIN
   persistence policy.

- If preparation fails: no database change; old token remains active.
- If the database commit fails: discard the pending blob; old token and PIN
  remain unchanged.
- If activation fails after commit: new token remains active but blocked; the
  pending blob is retained for retry. The UI must say that the token was
  replaced but PIN activation failed.
- When the new token requests no persistence, activation must not retain the
  old persisted key material.

### Permission Repointing

- Use certificate IDs/fingerprints, never labels.
- Preserve assignment name, principal, approval requirement, and enabled state.
- `Configure` bumps the revision.
- Disabled assignments move if their old certificate is mapped; otherwise they
  stay disabled on the retired certificate.
- In-flight jobs fail closed after the revision bump.

### Auditing

Record one migration event with:

- mode (new token / current token certificates);
- old and new registration IDs and serials;
- old and new certificate fingerprints;
- mapping choices;
- counts of repointed, unchanged, and left-disabled assignments;
- operator ID and outcome.

Never record the PIN, the encrypted blob, or certificate private material.

## UI Design

- Tokens page: single **Migrate** button.
- Entry dialog: two paths.
- Migration wizard: source summary, target scan, PIN/settings, mapping, review.
- Add Token wizard: unchanged.
- Mapping rows: old label, thumbprint, permission count and state, target select.
- Review: old/new token, certificate counts, permission counts, warnings about
  in-flight jobs and PIN activation.
- Blocked/empty states: reason at the failing step; no blank tables.
- Token Details: remove the old certificate refresh action. The Migrate button
  is the single reconciliation entry point.

## Security

- Fresh MFA for preview and commit.
- Encrypted PIN only; no plaintext PIN in the browser-to-web request or logs.
- Transient PIN decrypted only in worker memory, used once, zeroized.
- No automatic permission transfer.
- Retired certificates and disabled tokens deny authorization.
- Commit is fail-closed; partial database state is impossible.
- PIN activation is fail-closed and recoverable.
- Concurrency snapshot prevents applying a stale mapping.

## Tests

- Mapping rules: enabled required, disabled optional, all assignments on a
  mapped certificate move.
- Disabled-only certificate left unmapped stays disabled on the retired
  certificate.
- Duplicate principal/certificate mapping blocks.
- Retired certificate with an enabled assignment appears in mapping.
- New-token path: source row, target selection, identity mismatch, no target,
  empty inventory, wrong PIN.
- Current-token path: unchanged, new-only, missing-with-permissions,
  reactivation, no change.
- Transaction ordering under the unique enabled-token index.
- Permission ID preservation, revision bump, in-flight fail-closed.
- PIN prepare/commit/activate success and failure paths.
- Transient PIN inventory does not write the active blob.
- Audit metadata and no PIN material.
- UI contract: Add Token behavior unchanged; Migrate entry; mapping includes
  disabled permissions; failure states; no empty screens.
- SoftHSM integration where practical.

## Documentation

Update:

- `docs/tokens-page-design.md`
- `docs/security-model.md`
- `docs/signing-permissions-design.md`
- `docs/installation.md`
- `docs/tui-installer.md`

The public website is a separate repository
(`semihkiroglu/sealforge-site`) and has its own copy change.

## Rollout

1. Backend preview/commit and transient PIN inventory.
2. PIN prepare/activate.
3. Migration wizard UI and mapping.
4. Remove the old refresh and label-migration paths.
5. Tests and documentation.

## Delivery

- Implementation merged to `main` as `25d73a2`; the image-publish Dockerfile
  fix followed as `28ef248`.
- Full suite: 1885 passed, 35 skipped, 0 failed. TUI contracts passed.
- VM: Web and Worker images rebuilt from `28ef248`; `/login` and `/health`
  returned 200. Worker PKCS#11 mount stayed read-only and the PC/SC child
  reported one visible reader. No database migrations were applied.
- Not verified: physical-token migration/signing E2E. SoftHSM tests were
  skipped on the local host because SoftHSM was unavailable.

## Open Questions

None. The approved decisions are:

- Add Token flow unchanged.
- Disabled-permission certificates remain selectable in mapping.
- PIN transition uses prepare, commit, activate.
- Two-slot PIN storage is deferred to multi-token support.
