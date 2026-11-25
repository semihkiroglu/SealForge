# Task 3 report — preserve audit HTTP metadata

## Outcome

PASS on merged tree.

- Branch: `refactor/audit-http-metadata`
- Task 2 base before merge: `50f4f1d`
- Merge commit: `5a0adf9511ede7ee6c8758cb80e1838bcc437594` (`origin/main` `409b1a1e8c22713cddfcfd087b572956f9463d57`)
- New migration: `src/SealForge.Infrastructure/Persistence/Migrations/20261125133337_PreserveAuditHttpMetadataInAccessEvents.cs`
- Designer: `20261125133337_PreserveAuditHttpMetadataInAccessEvents.Designer.cs`
- Previous migration: `20261124154350_REALMS001_ExplicitProviderAndName`

## Sequence

1. Backed up Task 3 WIP to `/tmp/opencode/task3-backup/` and stashed only the four Task 3 paths. Untracked `docs/superpowers/` stayed in place and unstaged.
2. Fetched `origin/main`, verified `409b1a1`, merged into the topic branch. Merge completed without conflicts.
3. Applied the stash. Snapshot auto-merged; test file applied cleanly.
4. The stashed migration/designer predated merged `REALMS001`; the designer model was stale. Regenerated the migration on the merged model with `dotnet ef migrations add`.
5. Inserted the preservation SQL before the generated drops and restore SQL after the generated `Down` columns.
6. Updated the test's previous-migration constant to `20261124154350_REALMS001_ExplicitProviderAndName`.

## Migration behavior

`Up` copies each audit row with any non-null `Endpoint`, `HttpMethod`, or `HttpStatus` into `access_events`, keeping the original `Id`, actor/request metadata, and all three transport values. `EventType` falls back to `Category`; null required `Outcome` and `ActorType` become `Unknown`. Audit rows remain, then the three audit columns are dropped.

`Down` re-adds the three nullable audit columns, disables `trg_audit_events_append_only`, restores values by matching original `Id` against `access_events`, then re-enables the trigger. `access_events` is only read; no access row is updated or deleted.

## Verification

Command, run on merged tree:

```text
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration" --logger "console;verbosity=minimal"
```

Result:

```text
Passed!  - Failed: 0, Passed: 7, Skipped: 0, Total: 7, Duration: 27 s
```

A pre-merge run of the same command also passed 7/7, but was discarded as ordering evidence after the user required merge-first. The reported result above is from the merged tree.

The regression seeds one row per HTTP field plus one row with no HTTP metadata, asserts copy and fallback behavior, asserts audit rows remain and audit columns disappear, then rolls back and asserts audit values return while access rows remain.

## Review follow-up

Independent review found two gaps on the committed Task 3 code.

1. `Down` intentionally keeps copied `access_events` rows, so a later `Up` re-inserted the same original IDs and failed on `PK_access_events`. The copy now ends with `ON CONFLICT ("Id") DO NOTHING`, which keeps existing append-only access rows untouched and lets `Down` → `Up` repeat safely.
2. The rollback test did not prove the audit append-only trigger was active again. It now starts a transaction, issues a real `UPDATE` against `audit_events`, expects `PostgresException` with SQLSTATE `P0001` and `audit_events is append-only: UPDATE is not permitted`, then rolls back. An unexpected success also rolls back on transaction disposal.

The same regression now migrates down, then up again, and asserts the three copied access rows and their transport values remain intact with no duplicate rows.

Focused verification of these follow-up edits passed before commit.

```text
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration" --logger "console;verbosity=minimal"
```

```text
Passed!  - Failed:     0, Passed:     7, Skipped:     0, Total:     7, Duration: 25 s - SealForge.Tests.dll (net10.0)
```

No project database was queried or modified. Only disposable Testcontainers databases were used.
