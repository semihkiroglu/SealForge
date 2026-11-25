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

## Fix round 2

### Changed behavior

Replaced all migration-source text scanning with executable EF migration inspection:

- `AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns` now instantiates every `Migration` type in `SealForge.Infrastructure` and inspects `Migration.UpOperations`. No source regex and no `.Designer.cs`/`.ModelSnapshot.cs` scanning remains.
- New internal helper `AuditHttpCopySql.ValidateOperations` requires:
  - a `SqlOperation` whose SQL is a valid copy into `access_events`;
  - a `DropColumnOperation` with `Table = "audit_events"` for `Endpoint`, `HttpMethod`, and `HttpStatus`;
  - the `SqlOperation` index precedes every matching `DropColumnOperation` index.
- New internal helper `AuditHttpCopySql.FindProblem` validates the SQL itself:
  - strips `--` line and `/* */` block comments before matching, so a commented-out copy is not a copy;
  - requires `INSERT INTO access_events` with an explicit parenthesized target column list containing all three metadata columns;
  - requires `SELECT ... FROM audit_events`;
  - splits the SELECT list on top-level commas and requires each metadata expression to be an actual column reference (bare, quoted, or table-qualified), with `NULL` and `AS` rejected, so `SELECT NULL AS "Endpoint"` fails.
- Added focused helper tests:
  - `AuditHttpCopySql_AcceptsCopyOfAllThreeSourceColumns` — valid statement passes.
  - `AuditHttpCopySql_RejectsNullAliasesForMetadataColumns` — the reviewer's false-positive SQL now fails.
  - `AuditHttpCopySql_RejectsCommentedOutCopy` — `--` and `/* */` copies fail.
  - `AuditHttpCopySql_RejectsCopyAfterDropColumn` — copy ordered after a drop fails.
- `AccessEventSchema_RetainsHttpMetadataColumns` snapshot assertions unchanged.
- No database is contacted; `UpOperations` only builds operations from the compiled migration classes.

### Command

```
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration" --logger "console;verbosity=minimal"
```

### Output

```
A total of 1 test files matched the specified pattern.
[xUnit.net 00:00:04.97]     SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns [FAIL]
  Failed SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns [338 ms]
  Error Message:
   No migration copies audit HTTP metadata into access_events before dropping audit_events Endpoint, HttpMethod and HttpStatus. Checked: InitialV1Create: ...; AddAuditFoundationAccessEvents: No INSERT INTO access_events statement.; ...; RATELIMIT001_AddActiveRateLimitBlocks: No SqlOperation inserts audit HTTP metadata into access_events.
  Stack Trace:
     at SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns() in .../MigrationSafetyTests.cs:line 509

Failed!  - Failed:     1, Passed:     5, Skipped:     0, Total:     6, Duration: 611 ms - SealForge.Tests.dll (net10.0)
```

Build succeeded. The only failing test is migration discovery, as required; all helper and snapshot tests pass.

### Implementation notes

- `Migration.UpOperations` is lazily built from the compiled `Up` method, so this inspects what EF would actually execute, not comments or dead code.
- The copy SQL is expected to read the same columns from `audit_events`. Task 3's migration must use explicit target columns and plain source columns, e.g. `SELECT "Endpoint", "HttpMethod", "HttpStatus" FROM audit_events`, or table-qualified equivalents.
- SQL validation is intentionally strict: `COALESCE(...)`, casts, and `NULL` placeholders fail. If Task 3 needs an expression, the helper must be extended deliberately.

## Fix round 3

### Changed behavior

`StripComments` now tracks PostgreSQL block-comment nesting depth. A `/*` inside an open block comment increments depth and a `*/` decrements it; the comment only ends when depth returns to zero. String and quoted-identifier handling and `--` line comments are unchanged.

Added the reviewer's exact nested-comment case to `AuditHttpCopySql_RejectsCommentedOutCopy`:

```sql
/* outer /* inner */
INSERT INTO access_events ("Endpoint", "HttpMethod", "HttpStatus")
SELECT "Endpoint", "HttpMethod", "HttpStatus" FROM audit_events;
*/
SELECT 1;
```

Before the fix the inner `*/` ended the comment early, leaving the INSERT visible and the copy check passing (red). After the fix the whole statement is comment text, so no executable copy is found (green).

### Red command and output

```
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpCopySql_RejectsCommentedOutCopy" --logger "console;verbosity=minimal"
```

```
[xUnit.net 00:00:04.20]     SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpCopySql_RejectsCommentedOutCopy [FAIL]
  Failed SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpCopySql_RejectsCommentedOutCopy [88 ms]
  Error Message:
   Assert.NotNull() Failure: Value is null
  Stack Trace:
     at SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpCopySql_RejectsCommentedOutCopy() in .../MigrationSafetyTests.cs:line 567

Failed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1, Duration: 161 ms - SealForge.Tests.dll (net10.0)
```

### Green command and output

Same single-test filter after the fix:

```
Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: 113 ms - SealForge.Tests.dll (net10.0)
```

### Focused suite

```
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration" --logger "console;verbosity=minimal"
```

```
[xUnit.net 00:00:14.33]     SealForge.Tests.AuditHttpMetadataMigrationTests.AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns [FAIL]
  Error Message:
   No migration copies audit HTTP metadata into access_events before dropping audit_events Endpoint, HttpMethod and HttpStatus. Checked: InitialV1Create: ...; RATELIMIT001_AddActiveRateLimitBlocks: No SqlOperation inserts audit HTTP metadata into access_events.

Failed!  - Failed:     1, Passed:     5, Skipped:     0, Total:     6, Duration: 2 s - SealForge.Tests.dll (net10.0)
```

Expected migration-discovery failure only; all 5 helper and snapshot tests pass.

## Report path

`/home/semih/.local/share/opencode/worktree/926b0c/audit-http-metadata/.superpowers/sdd/2026-11-25-audit-http-metadata/task-1-report.md`
