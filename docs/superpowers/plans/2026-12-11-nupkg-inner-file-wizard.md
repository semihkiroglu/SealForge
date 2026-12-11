# NUPKG inner-file selection and package wizard — implementation plan

Date: 2026-12-11
Design: `docs/superpowers/specs/2026-12-11-nupkg-inner-file-wizard-design.md`

## Outcome

A `.nupkg` job can sign exact package-relative `.exe`/`.dll` paths selected in
the Web UI wizard or submitted directly through the API. The existing
extension-based selector keeps working, but now preserves already-signed files
instead of failing. Exact selections are strict: a signed selected path fails
the job. No double signing, no glob patterns, and no public inspect endpoint.

Every non-`.nupkg` artifact keeps the current single-step New Job flow.

## Exclusions

- Glob selectors, wildcard API fields, and an inspect API endpoint.
- Publisher signature validation or signer metadata for preserved files.
- Replacing or stripping existing Authenticode signatures.
- Changes to authorization, approval, PIN, timestamp, download, or
  package-only signing.

## Current code map

- Job aggregate: `src/SealForge.Domain/Entities/SigningJob.cs`
- Persistence: `src/SealForge.Infrastructure/Persistence/Configurations/EntityConfigurations.cs`
- API submission: `src/SealForge.Web/Program.cs`
- Status DTO: `src/SealForge.Application/Dtos/SigningJobStatusResponse.cs`
- Preflight: `src/SealForge.Application/Services/NupkgInnerSigningPreflight.cs`
- Limits: `src/SealForge.Application/Services/NupkgInnerLimitPolicyEvaluator.cs`
- Worker: `src/SealForge.Application/Services/SigningJobProcessor.cs`
- Workspace: `src/SealForge.Application/Services/NupkgInnerPackageWorkspace.cs`
- Stale recovery: `src/SealForge.Worker.Jsign/StaleProcessingJobRecoveryService.cs`
- New Job modal: `src/SealForge.Web/Components/Pages/Jobs.razor`
- Job details: `src/SealForge.Web/Components/Pages/Admin/Jobs/SigningJobDetailsDialog.razor`
- Resources: `src/SealForge.Web/Resources/SharedResource.resx`, `SharedResource.tr.resx`
- Storage: `src/SealForge.Infrastructure/Storage/LocalArtifactStorage.cs`
- Retention: `src/SealForge.Infrastructure/Services/ArtifactRetentionService.cs`

## Tasks

### 1. Domain selection model

Files: `SigningJob.cs`, `NupkgInnerSelectionTests.cs`.

- Add an immutable exact-entry selection to `SigningJob`:
  - `IReadOnlyList<string> NupkgInnerEntries`.
  - `SelectNupkgInnerEntries(IReadOnlyList<string>)`.
- Enforce:
  - only `.nupkg` jobs,
  - only while status is `Created`,
  - entries non-empty, at most 64, `.exe`/`.dll` only,
  - no whitespace, backslash, leading slash, `.`/`..` segment, or control
    character,
  - exact selection and extension selection are mutually exclusive.
- Keep `NupkgInnerArtifactTypes` for legacy extension mode.
- Add a computed `HasNupkgInnerSelection` used by the processor and recovery.

Check: focused domain tests prove package-only, extension, exact, conflict, and
immutability behavior.

### 2. Persistence and status contract

Files: `EntityConfigurations.cs`, generated EF migration and snapshot,
`SigningJobStatusResponse.cs`, `PostgreSqlPersistenceTests.cs`.

- Map `NupkgInnerEntries` to a JSON text column named `NupkgInnerEntries`,
  default `[]`.
- Generate an additive migration; no existing column changes.
- Echo exact entries in `SigningJobStatusResponse`.
- Keep `innerExtensions` response behavior unchanged.

Check: PostgreSQL test round-trips exact entries and package-only jobs; existing
jobs read as package-only.

### 3. API request parsing and validation

Files: `Program.cs`, `ApiIntegrationTests.cs`, `docs/developer/api.md`.

- Parse repeated `innerEntries` multipart fields.
- Reject:
  - `innerExtensions` and `innerEntries` in the same request,
  - `innerEntries` on a non-`.nupkg`,
  - empty, duplicate, unsupported-extension, unsafe, absolute, backslash,
    traversal, or over-64 paths.
- Call `SelectNupkgInnerEntries` before enqueue.
- Pass the selection to `NupkgInnerLimitPolicyEvaluator`.
- Keep legacy `innerExtensions` behavior at the wire level, but its worker
  semantics change to preserve signed candidates.
- Add the exact selection to submission audit metadata, bounded to entry count
  and paths.

Check: API integration tests cover exact success, both-selector 400,
non-package 400, invalid paths, echo in status, and unchanged package-only
responses.

### 4. Preflight selection and candidate classification

Files: `NupkgInnerSigningPreflight.cs`, `NupkgPreflightTests.cs`.

- Extend `InspectAsync` to accept either extension types or exact entries.
- Keep whole-archive validation (central directory, unsafe paths, duplicate
  aliases, declared totals, signed outer package).
- Extension mode:
  - count `.exe`/`.dll` candidates; more than 64 fails
    `LimitExceeded` before signing,
  - classify each candidate as unsigned or already signed,
  - return unsigned entries as selected and signed entries as preserved,
  - no candidates → `NoMatchingFiles`,
  - candidates but no unsigned → `NoUnsignedFiles` / new error enum.
- Exact mode:
  - resolve each requested path by ordinal name; missing → `MissingEntry`,
  - reject directories, non-PE, oversized entries, and signed entries,
  - sign only the requested list.
- Add a UI inspection result:
  - `Signable`, `AlreadySigned`, `InvalidPe`, `TooLarge`, with path and size;
  - stop candidate inspection at 65 and report the limit; the UI blocks inner
    selection in that case.
- Reuse the same PE and certificate-table helpers; do not duplicate parsing in
  the Web project.

Check: preflight unit tests for all statuses, zero-candidate semantics, exact
missing/case mismatch, and the 64-candidate limit.

### 5. Worker behavior and recovery

Files: `SigningJobProcessor.cs`, `NupkgInnerLimitPolicyEvaluator.cs`,
`StaleProcessingJobRecoveryService.cs`, `NupkgInnerSigningProcessorTests.cs`.

- Run the inner stage when either extension types or exact entries are set.
- Pass the exact selection through upload-time policy evaluation and worker
  preflight; both must measure the same entries.
- Sign, timestamp, and verify only selected unsigned entries.
- Preserve unselected package bytes exactly.
- Audit inner success with signed and preserved counts; audit failure with the
  failing entry and error code.
- Map `NoUnsignedFiles` to `NUPKG_INNER_NONE_UNSIGNED`.
- Include exact-selection jobs in stale workspace cleanup.

Check: processor tests prove:
- signed dependency preserved and its hash unchanged,
- unsigned own DLL signed,
- exact selected signed path fails before key access,
- all-signed extension selection fails with the new code,
- no download on verification failure.

### 6. Abandoned prepared-input cleanup

Files: `IArtifactStorage.cs`, `LocalArtifactStorage.cs`,
`ArtifactRetentionService.cs`, storage/retention tests.

- Add `CleanupAbandonedInputsAsync(activeReferences, minimumAge, ct)`.
- Implement the local sweep like the abandoned-output sweep, using
  `SafeArtifactFile.Delete`.
- In retention, collect every job `InputArtifactReference` as active and delete
  unreferenced inputs older than 24 hours.
- Log and audit the removed count without exposing paths.

Check: a referenced input survives; an old unreferenced input is deleted; a new
unreferenced input survives.

### 7. Web wizard state and upload lifecycle

Files: `Jobs.razor`, new CSS in `wwwroot/app.css`, bUnit tests.

- Keep the current single-step modal when no `.nupkg` is queued.
- When a `.nupkg` is queued, render the two-step `MudStepper` shell:
  - Step 1: permission, files, **Next**.
  - Step 2: package cards, **Sign**.
- `Next`:
  - revalidate permission and session,
  - upload and detect every pending file,
  - inspect every `.nupkg`,
  - keep prepared artifact references in memory,
  - create no job rows yet,
  - fail atomically: one upload/detection failure removes all prepared inputs
    and stays on step 1.
- Step 2 cards:
  - list candidates with path and size,
  - enable only `Signable` rows,
  - disable `AlreadySigned`, `InvalidPe`, and `TooLarge` with a reason,
  - default-check all signable entries,
  - provide select-all-unsigned and none,
  - block inner selection above 64 candidates and offer package-only,
  - package-only when no entries are selected.
- Back:
  - keep prepared uploads only if permission and the file queue are unchanged,
  - otherwise delete prepared inputs, clear inspections, and re-prepare on the
    next Next.
- Final `Sign` is all-or-nothing:
  - revalidate every permission and limit,
  - create all jobs, save once, enqueue all,
  - on any error, queue none and keep prepared inputs for correction.
- Cancel/close/dispose:
  - delete every prepared but uncommitted input,
  - reset wizard state and selections.
- Show exact entries in job details; keep extension display for legacy jobs.
- Add EN/TR resource keys; do not hardcode user-facing text.

Check: bUnit tests for no-stepper non-nupkg, two-step nupkg, disabled signed
rows, default selections, select-all/none, >64 block, back invalidation,
cancel cleanup, mixed queue, and multi-package cards.

### 8. Upload-time inspection integration

Files: `Jobs.razor`, `NupkgInnerSigningPreflight.cs` or a small
`NupkgInnerInspectionService` in `src/SealForge.Application/Services/`.

- Inspect a stored package through `PrepareForProcessingAsync`.
- Return candidates and inspection errors without signing.
- Map unsafe/invalid archive errors to a user-readable card error and allow
  package-only signing.
- Do not inspect entries by extracting them; read ZIP prefixes only.

Check: UI test with a signed dependency and unsigned own DLL shows the correct
disabled/checked rows. Invalid PE and oversized fixtures are disabled.

### 9. Documentation and localization

Files: `docs/developer/api.md`, `docs/developer/security-model.md`,
`docs/developer/testing.md`, both resource files, any operator UI guide.

- Document exact `innerEntries` examples and extension-mode preservation.
- Document strict exact-mode failure and the no-double-signing rule.
- Document the new code `NUPKG_INNER_NONE_UNSIGNED` and zero-candidate codes.
- Document the 64-candidate rule and the 24-hour prepared-input sweep.
- Add all new UI strings in EN and TR with matching keys.

Check: resource parity/unique-English tests pass; docs describe only supported
fields.

### 10. Verification and release preparation

- Run focused tests per task during implementation.
- Run the full suite with Docker:
  ```bash
  dotnet restore
  dotnet build
  dotnet test
  ```
- Run the release content check:
  ```bash
  bash tests/ci/build-release.sh --version v1.0.0 --check
  ```
- Refresh `install-manifest.sha256` after the final content change and re-run
  the check.
- Rebuild both Web and Worker images for VM verification.

Check: zero warnings, full suite green, manifest check RC 0, VM login/health
200, and a real nupkg job with one signed dependency and one unsigned own DLL
produces a package whose dependency hash is unchanged and whose own DLL carries
the authorized signature.

## Risks and rollback

- **Database migration:** additive column only. Do not apply it to the VM
  without explicit operator approval; local verification uses Testcontainers.
  Rollback is dropping the new column after reverting the application.
- **Prepared uploads:** new unreferenced-input sweep must never delete a
  referenced job input. Active references come from all job rows.
- **Batch commit:** one transaction; a failure must not enqueue a partial batch
  or leave unreferenced jobs.
- **Legacy behavior change:** extension mode no longer fails on already-signed
  candidates. This is intentional and documented.
- **Limits:** extension mode still caps candidates at 64; exact mode caps the
  requested list. The UI must not submit a default selection above either cap.
- **Worker rollback:** the Web must not deploy before the Worker supports exact
  entries, so deploy both together.

## Acceptance

- UI: package wizard lists contents; signed rows disabled; selectable
  unsigned rows; exact paths submitted.
- API: exact `innerEntries` works; both selectors rejected; status echoes the
  selection.
- Worker: signed dependencies preserved byte-for-byte; selected unsigned files
  signed and verified; exact signed selections fail closed.
- Legacy extension jobs still work and now preserve signed files.
- No double signatures, no globs, no inspect endpoint.
