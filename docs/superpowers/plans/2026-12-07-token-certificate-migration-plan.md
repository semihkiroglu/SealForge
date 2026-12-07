# Token and Certificate Migration Implementation Plan

- Design: [2026-12-07-token-certificate-migration-design.md](../specs/2026-12-07-token-certificate-migration-design.md)
- Baseline: `e1e6a99` (`fix(token): bind status to registered token identity`)
- Status: Implemented and merged; see the design Delivery section
- Scope: V1 single-token deployment

## Outcome

Replace the separate label-based permission migration and certificate inventory
refresh with one explicit **Migrate** flow on the Tokens page:

- move to a new physical token;
- update certificates on the current token.

The operator maps old certificates to new certificates before anything is
written. Enabled permissions require a mapping. Disabled permissions remain
visible and can be mapped now. Add Token stays unchanged.

## Exclusions

- V2 multi-token runtime.
- Two-slot PIN storage.
- Automatic permission transfer.
- Draining in-flight jobs.
- Changes to `AddTokenAsync`, `SaveWizardAsync`, or `RegisterAsync`.
- Website (`semihkiroglu/sealforge-site`) copy changes.

## Acceptance Criteria

- Tokens page has one **Migrate** button when a token is registered.
- Entry dialog offers new-token and current-token certificate paths.
- No database write happens before the final commit.
- Old certificates referenced by any assignment, enabled or disabled, are
  listed with a target selector.
- A target is required for an old certificate with at least one enabled
  assignment.
- A disabled-only old certificate may be mapped now or left retired; nothing is
  silently disabled or re-enabled.
- Old-to-new mapping uses certificate fingerprints, never labels.
- Target certificates pass code-signing policy and live private-key validation.
- Duplicate principal/certificate results block the commit.
- New-token commit retires the old token, activates the new token, and repoints
  assignments in one database transaction.
- PIN transition uses prepare, database commit, activate. Activation failure
  leaves the new token active but blocked and retryable.
- Permission revisions bump; in-flight jobs fail closed.
- Audit records the migration without PIN material.
- Add Token behavior and tests remain unchanged.
- Full test suite passes.

## Task Order

### Task 1: Add migration contracts

Files:

- `src/SealForge.Application/Dtos/TokenMigration.cs`
- `src/SealForge.Application/Interfaces/ITokenMigrationService.cs`

Add:

- `TokenMigrationMode` (`NewToken`, `CurrentTokenCertificates`).
- Source/target token identity DTOs.
- Certificate candidate DTO with fingerprint, thumbprint, label, key ID,
  eligibility, and assignment counts.
- Old-to-new mapping DTO keyed by old certificate ID and new fingerprint.
- Preview snapshot DTO containing source registration ID, certificate
  fingerprints, assignment IDs/revisions, and target inventory fingerprints.
- Preview and commit request/result DTOs.

Keep mapping and snapshot types immutable records. Do not expose DER or PIN.

Check:

```bash
dotnet build src/SealForge.Application/SealForge.Application.csproj --nologo
```

### Task 2: Add current-token preview

Files:

- `src/SealForge.Web/Services/AdminTokenMigrationService.cs`
- `src/SealForge.Web/Program.cs`
- `tests/SealForge.Tests/AdminTokenMigrationServiceTests.cs`

Implement `PreviewCurrentTokenAsync`:

- Read the enabled registration and all its certificates, including retired
  rows referenced by assignments.
- Read assignment counts and enabled/disabled state per certificate.
- Read the current token inventory with the stored PIN through
  `WorkerTokenSlotsService.GetEnrollmentInventoryAsync`.
- Produce unchanged/new/missing/reactivatable sets and the snapshot.
- Perform no writes.

Register the service as scoped.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~AdminTokenMigrationServiceTests
```

### Task 3: Add current-token commit

Files:

- `src/SealForge.Web/Services/AdminTokenMigrationService.cs`
- `tests/SealForge.Tests/AdminTokenMigrationServiceTests.cs`

Implement `CommitCurrentTokenAsync`:

- Require fresh MFA.
- Re-read the registration, certificates, and assignments.
- Re-scan the current token and compare the snapshot; abort on any change.
- Validate mappings:
  - required for enabled assignments;
  - optional for disabled-only assignments;
  - target code-signing eligibility;
  - live key verification through `ICertificateKeyVerifier`;
  - no duplicate principal/certificate assignment.
- Add new certificates, retire missing certificates, repoint mapped assignments,
  bump revisions, and audit in one transaction.
- Leave unmapped disabled assignments on their retired certificate.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~AdminTokenMigrationServiceTests
```

### Task 4: Add transient encrypted-PIN inventory

Files:

- `src/SealForge.Application/Interfaces/IEncryptedPinStore.cs`
- `src/SealForge.Worker.Jsign/EncryptedPinStore.cs`
- `src/SealForge.Worker.Jsign/Pkcs11KeyAccessProvider.cs`
- `src/SealForge.Worker.Jsign/Program.cs`
- `tests/SealForge.Tests/EncryptedPinStoreTests.cs`
- `tests/SealForge.Tests/AuthenticatedTokenInventoryTests.cs`

Add a worker path that:

- accepts a token identity and an encrypted PIN blob;
- decrypts the blob in memory;
- runs one authenticated inventory session;
- zeroizes the plaintext;
- never writes or activates the active PIN blob.

Add a `Pkcs11KeyAccessProvider` overload that accepts the transient PIN.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~EncryptedPinStoreTests
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~AuthenticatedTokenInventoryTests
```

### Task 5: Add new-token preview

Files:

- `src/SealForge.Web/Services/WorkerTokenSlotsService.cs`
- `src/SealForge.Web/Services/AdminTokenMigrationService.cs`
- `tests/SealForge.Tests/AdminTokenMigrationServiceTests.cs`

Implement `PreviewNewTokenAsync`:

- Accept the current registration ID, target token identity, operational
  settings, and encrypted PIN.
- Read the target inventory through the transient worker endpoint.
- Validate target identity, PIN, certificate DER, and eligibility.
- Return source assignment summaries and target certificate candidates.
- Perform no writes.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~AdminTokenMigrationServiceTests
```

### Task 6: Split PIN storage into prepare and activate

Files:

- `src/SealForge.Application/Interfaces/IEncryptedPinStore.cs`
- `src/SealForge.Worker.Jsign/EncryptedPinStore.cs`
- `src/SealForge.Worker.Jsign/Program.cs`
- `src/SealForge.Web/Services/WorkerPinSecretService.cs`
- `tests/SealForge.Tests/EncryptedPinStoreTests.cs`

Add:

- `PrepareEncryptedBlobAsync`: validate and stage the blob without changing the
  active blob or zeroization state.
- `ActivatePreparedBlobAsync`: atomically publish the staged blob and apply the
  active token PIN-persistence policy.
- `DiscardPreparedBlobAsync`: remove the staged blob.

Rules:

- Prepare failure or database failure leaves the old PIN active.
- Activate failure leaves the new token blocked and the staged blob available
  for retry.
- No plaintext PIN is logged or persisted.
- Existing `StoreEncryptedBlobAsync` behavior stays unchanged for Add Token.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~EncryptedPinStoreTests
```

### Task 7: Add new-token commit

Files:

- `src/SealForge.Web/Services/AdminTokenMigrationService.cs`
- `tests/SealForge.Tests/AdminTokenMigrationServiceTests.cs`

Implement `CommitNewTokenAsync`:

- Require fresh MFA.
- Re-read source registration, assignments, and snapshot.
- Re-scan the target token with the transient PIN.
- Validate mappings and live keys.
- Prepare the new PIN.
- In one database transaction:
  1. retire the old token and certificates and save;
  2. insert the new token and certificates, repoint assignments, bump revisions,
     and save;
  3. commit.
- Activate the prepared PIN after commit.
- On activation failure return success with a warning and a retry path; the new
  token is active but blocked.
- On any pre-commit failure discard the prepared PIN.
- Audit old/new registration IDs, serials, fingerprints, mapping, counts, and
  outcome.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~AdminTokenMigrationServiceTests
```

### Task 8: Build the migration entry UI

Files:

- `src/SealForge.Web/Components/Pages/Admin/Tokens/TokenMigrationDialog.razor`
- `src/SealForge.Web/Components/Pages/Admin/Tokens/Index.razor`
- `tests/SealForge.Tests/HardwareTokenStatusUiContractTests.cs`
- `tests/SealForge.Tests/TokenMigrationUiContractTests.cs`

Add:

- Single **Migrate** button; remove the old `Migrate permissions` button and
  confirmation dialog.
- Entry dialog with the two paths.
- Current-token path stops with a reason when the token is not attached.
- New-token path lists the registered source first and found targets below.
- Add Token wizard and its tests remain unchanged.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~TokenMigrationUiContractTests
```

### Task 9: Add the mapping and review steps

Files:

- `src/SealForge.Web/Components/Pages/Admin/Tokens/TokenMigrationDialog.razor`
- `src/SealForge.Web/Services/AdminTokenMigrationService.cs`
- `tests/SealForge.Tests/TokenMigrationUiContractTests.cs`

Add:

- PIN/settings step for the new-token path.
- Mapping rows for every old certificate referenced by any assignment.
- Enabled targets required; disabled-only targets optional and visible.
- New certificates without mappings shown as "added without permissions".
- Review screen with old/new token, certificate counts, permission counts, and
  in-flight job warning.
- Blocking reasons at the failing step; no empty tables.

Check:

```bash
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --filter FullyQualifiedName~TokenMigrationUiContractTests
```

### Task 10: Remove superseded paths

Files:

- `src/SealForge.Application/Interfaces/ITokenConfigurationService.cs`
- `src/SealForge.Web/Services/AdminTokenConfigurationService.cs`
- `src/SealForge.Web/Components/Pages/Admin/Tokens/Index.razor`
- Tests that reference the old methods.

Remove:

- `RefreshInventoryAsync` and `MigratePermissionsFromPreviousAsync` from the
  interface and implementation.
- Old UI handlers, dialogs, and tests.

Check:

```bash
rg -n "RefreshInventoryAsync|MigratePermissionsFromPreviousAsync|Migrate permissions" src tests
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-build
```

### Task 11: Documentation

Files:

- `docs/tokens-page-design.md`
- `docs/security-model.md`
- `docs/signing-permissions-design.md`
- `docs/installation.md`
- `docs/tui-installer.md`

Document:

- one Migrate entry and the two paths;
- explicit fingerprint mapping;
- disabled permissions remain visible;
- no automatic transfer;
- PIN prepare/commit/activate;
- in-flight job behavior;
- Add Token unchanged.

Check:

```bash
git diff --check
```

### Task 12: Final verification

Run:

```bash
dotnet build SealForge.sln --nologo
dotnet test --no-build --nologo
bash tests/ci/verify-tui-contracts.sh
```

Acceptance evidence:

- full suite result line;
- focused migration tests;
- UI contract tests;
- no references to the removed paths;
- `git diff --check` clean.

## Risks and Rollback

- **PIN activation is external to PostgreSQL.** Prepare/activate must leave the
  old PIN active until commit and leave a retry path after commit.
- **Unique enabled-token index.** Retire and save the old token before inserting
  the new enabled token inside one transaction.
- **TOCTOU.** Commit must re-scan and compare the preview snapshot; stale
  mappings abort.
- **Large Blazor page.** Keep the migration wizard in its own component; do not
  refactor the Add wizard.
- **In-flight jobs.** Revision bumps fail closed; operators get a warning.
- Rollback for a failed migration is the database transaction. The staged PIN
  is discarded before commit; after commit, retry activation.

## Open Decisions

None. The approved decisions are recorded in the design document.
