# Task 1 report — failing contract tests

- Status: complete. Red expectations confirmed before implementation; no production code touched.
- Commit: `f3d84b3466ff89a1376dc11d9c80a4368e1c8554` — `test(audit): add contract tests for HTTP metadata removal`
- Test summary: focused run `dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditLogExport|FullyQualifiedName~AuditHttpMetadataMigration"` — Failed 6, Passed 49, Total 55 (expected red).

## What changed

`tests/SealForge.Tests/AuditLogExportTests.cs`
- `CreateRows_MapsStructuredFields_AndExcludesSourceIp` no longer passes or asserts `Endpoint`, `HttpMethod`, `HttpStatus`.
- `ToJson_UsesCamelCaseUtcSchema_AndDoesNotExposeSourceIp` asserts the JSON row has no `endpoint`, `httpMethod`, or `httpStatus` property.
- `ToCsv_EscapesValues_AndDoesNotExposeSourceIp` expects the header without the three transport columns and asserts none of those names appear.

`tests/SealForge.Tests/AuditLogExportIntegrationTests.cs`
- Seed helper `MakeEvent` no longer passes transport fields; all seed calls updated.
- `ExportCsv_HeaderRow` expects the CSV header without `Endpoint,HttpMethod,HttpStatus`.
- New `ExportCsv_NoHttpMetadataColumns` and `ExportJson_NoHttpMetadata` assert absence in live export output.
- `ExportCsv_NoSourceIp`, sanitization, filtering, auth, and pagination expectations unchanged.

`tests/SealForge.Tests/MigrationSafetyTests.cs`
- New `AuditHttpMetadataMigrationTests` class:
  - `AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns` locates the migration that both contains `INSERT INTO access_events` and drops `audit_events` `Endpoint`/`HttpMethod`/`HttpStatus`, then asserts the copy index precedes each `DropColumn`.
  - `AccessEventSchema_RetainsHttpMetadataColumns` asserts the model snapshot's `AccessEvent` entity still maps `Endpoint`, `HttpMethod`, `HttpStatus` to `access_events`.

## Expected red output (before implementation)

- `AuditLogExportFormatterTests.ToCsv_EscapesValues_AndDoesNotExposeSourceIp` — header starts with `...,Endpoint,HttpMethod,HttpStatus,...`.
- `AuditLogExportFormatterTests.ToJson_UsesCamelCaseUtcSchema_AndDoesNotExposeSourceIp` — JSON still exposes `endpoint`.
- `AuditLogExportIntegrationTests.ExportCsv_HeaderRow` — live header still includes the three columns.
- `AuditLogExportIntegrationTests.ExportCsv_NoHttpMetadataColumns` — found `Endpoint` in header.
- `AuditLogExportIntegrationTests.ExportJson_NoHttpMetadata` — found `"endpoint": null`.
- `AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns` — no migration copies audit HTTP metadata and drops the columns.
- `AuditHttpMetadataMigrationTests.AccessEventSchema_RetainsHttpMetadataColumns` passed (AccessEvent HTTP schema already intact).

## Concerns

- The export integration suite takes about 2–3 minutes with `-m:1`; rerun it after Task 2.
- Migration test intentionally matches on `INSERT INTO access_events` and `DropColumn` text in the migration source. Task 3 must keep both in one migration, with the copy before the drops.
- Baseline full-suite failures (bUnit UI wait timeouts) are unrelated and were not investigated, per instructions.
- Existing untracked `docs/superpowers/` left untouched.

## Fix round 1

### Changed behavior

`MigrationSafetyTests.cs` now verifies the content of the copy statement, not only its position:

- Locates `INSERT INTO access_events` with whitespace/case-insensitive regex (`INSERT\s+INTO\s+access_events`).
- Extracts the statement up to the first `;` and splits it at `SELECT` and `FROM ... audit_events` (optional schema/quoting, case-insensitive).
- Asserts the insert target column list names `Endpoint`, `HttpMethod`, and `HttpStatus`.
- Asserts the `SELECT` source expression list selects the same three fields from `audit_events`.
- Keeps the copy-before-each-`DropColumn` ordering check, and keeps `AccessEventSchema_RetainsHttpMetadataColumns`.

An unrelated insert or a comment mentioning the table no longer satisfies the test.

### Command

```
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration"
```

### Output

```
Test run for .../SealForge.Tests/bin/Debug/net10.0/SealForge.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.
[xUnit.net 00:00:13.98]     SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns [FAIL]
  Failed SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns [243 ms]
  Error Message:
   No migration copies audit HTTP metadata into access_events and drops audit_events Endpoint, HttpMethod and HttpStatus.
  Stack Trace:
     at SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns() in .../MigrationSafetyTests.cs:line 508

Failed!  - Failed:     1, Passed:     1, Skipped:     0, Total:     2, Duration: 698 ms - SealForge.Tests.dll (net10.0)
```

Build succeeded; the expected red is still the existing "no migration" assertion. `AccessEventSchema_RetainsHttpMetadataColumns` passes.

## Report path

`/home/semih/.local/share/opencode/worktree/926b0c/audit-http-metadata/.superpowers/sdd/2026-11-25-audit-http-metadata/task-1-report.md`
