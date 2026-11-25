# Task 2 Report — Remove HTTP fields from business audit

## Status

DONE

Base: `9cd31e447361953c5237af116191ebb2d33a83d9`
Branch: `refactor/audit-http-metadata`

## Test-driven sequence

1. Added assertions to `AuditLogUiTests.DetailsModal_ShowsSanitizedPayload_AndTableHasNoInlinePayload`:
   modal text must not contain `HTTP method`, `HTTP status`, or `Endpoint`.
2. Ran that single test before production edits: RED.
   Failure: `Assert.DoesNotContain() Failure: Sub-string found` for `"HTTP method"` at `AuditLogUiTests.cs:190`.
3. Applied production edits.
4. Focused run GREEN: 58 passed, 0 failed.

Command:

```
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 \
  --filter "FullyQualifiedName~AuditLogExport|FullyQualifiedName~AuditLogUiTests" \
  --logger "console;verbosity=minimal"
```

Result: `Passed! - Failed: 0, Passed: 58, Skipped: 0, Total: 58` (3 m 56 s), build succeeded.

An earlier invocation of the same command was killed by the host (exit 137 SIGKILL) during test startup. Re-running the exact command after the split checks succeeded; the same 58 tests passed. Split checks also passed: `AuditLogUiTests` 5/5, `AuditLogExport` 53/53.

Task 1 migration test remains expected red and was outside this filter.

## Changes

- `src/SealForge.Application/Interfaces/IAuditService.cs`: removed `Endpoint`, `HttpMethod`, `HttpStatus` from `AuditRecord` only. `AccessRecord` unchanged.
- `src/SealForge.Domain/Entities/AuditEvent.cs`: removed the three properties, constructor parameters, and assignments.
- `src/SealForge.Infrastructure/Services/AuditEventFactory.cs`: removed the three mappings from `Create(AuditRecord)` only. `Create(AccessRecord)` unchanged.
- `src/SealForge.Infrastructure/Persistence/Configurations/EntityConfigurations.cs`: removed `Endpoint`/`HttpMethod` configuration from `AuditEventConfiguration` only. `AccessEventConfiguration` unchanged.
- `src/SealForge.Application/Services/AuditLogExportFormatter.cs`: removed fields from CSV header, CSV row, JSON row mapping, and `AuditLogExportRow`.
- `src/SealForge.Web/Components/Pages/Admin/Audit/Index.razor`: removed HTTP method, HTTP status, and endpoint detail rows from the audit details Info tab.
- `tests/SealForge.Tests/AuditLogUiTests.cs`: added the three omission assertions.

Preserved: `SourceIp`, job ID, correlation ID, request ID, actor metadata, all other audit fields; `AccessRecord`, `AccessEvent`, and `Create(AccessRecord)` HTTP fields and mapping.

Not touched: model snapshot, migrations, `MigrationSafetyTests`, other Task 1 tests.

## Concerns

- No production `AuditRecord` caller passed the removed fields, so no audit-only test callsite needed updating.
- Schema/snapshot still contain the audit columns until Task 3.
