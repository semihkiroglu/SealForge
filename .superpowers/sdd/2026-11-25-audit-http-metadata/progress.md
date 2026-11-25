# SDD ledger — plan: docs/superpowers/plans/2026-11-25-audit-http-metadata.md

BASE: b6c3e555cc87f01cc2c47236ac00eadd464e023f
Workspace: `/home/semih/.local/share/opencode/worktree/926b0c/audit-http-metadata`
Branch: `refactor/audit-http-metadata`
Spec: `docs/superpowers/specs/2026-11-25-audit-http-metadata-design.md`

## Tasks

- [x] Task 1: Update focused tests; confirm expected red.
- [x] Task 2: Remove HTTP metadata from business audit model, UI, and exports.
- [x] Task 3: Migrate legacy metadata to `access_events`; drop audit columns; update snapshot.
- [x] Task 4: Run focused and full verification; review final diff.
- Task 1 implementer: `free-coding`, session `ses_dee076ad1ffe3p2fkUgfUVrEQo`; base `b6c3e555cc87f01cc2c47236ac00eadd464e023f`.
- Task 1 commit: `f3d84b3466ff89a1376dc11d9c80a4368e1c8554`.
- Task 1 reviewer: spec PASS; quality NEEDS FIX. Migration test must assert selected HTTP fields come from `audit_events`, not only that an insert precedes drops.
- Task 1 fix round 1: commit `beba9ea65396f825bf729f2392c2da0aef9aaa14`; re-review NOT ADDRESSED.
- Task 1 fix round 2: commit `41156093cef57d51bc4342b8c6570a49b57538cc`; re-review NOT ADDRESSED.
- Task 1 fix round 3: commit `9cd31e447361953c5237af116191ebb2d33a83d9`; scoped re-review PASS.
- Task 2 commit: `50f4f1d`; scoped review PASS.
- Task 2 reviewer: `deepseek/deepseek-flash`, session `ses_ded6f4a35ffeNha74kq8Kquqtb`; user requested no Astra.
- Task 2 review: spec PASS; quality APPROVED; no findings.
- Task 3 implementer: `free-coding`, session `ses_ded6a0bd9ffer5zb75B5Un5yu8`; base `50f4f1d`.

## Pre-flight conflict scan

| Tasks | Shared file/interface | Producer → consumer | Finding and ruling |
|---|---|---|---|
| 1 ↔ 2 | `AuditLogExportTests.cs`, `AuditLogExportIntegrationTests.cs` | Tests define removed export fields; production changes satisfy them. | Intentional red-first dependency; run export tests before and after Task 2. |
| 1 ↔ 3 | `MigrationSafetyTests.cs` | Test asserts copy-before-drop migration; Task 3 supplies it. | Intentional red-first dependency; migration assertion must inspect ordered operations/SQL, not only strings. |
| 2 ↔ 3 | `AuditEvent`, EF mapping, migration snapshot | Task 2 removes CLR/config fields; Task 3 aligns DB schema and snapshot. | Sequential dependency; Task 3 owns migration and snapshot generation. |
| 1 ↔ 4 | Focused test files | Task 1 writes expectations; Task 4 runs them. | No conflict; preserve tests and report exact results. |
| 2 ↔ 4 | Audit model/UI/export | Task 2 changes behavior; Task 4 verifies absence. | No conflict; inspect all diff consumers and export schema. |
| 3 ↔ 4 | Migration/snapshot | Task 3 changes schema path; Task 4 verifies migration evidence. | No live DB; verify migration operations and tests only. |

## Per-task self-check

| Task | Internal consistency |
|---|---|
| 1 | Tests must assert audit export omits transport keys while access-event schema remains; migration test must fail before migration exists. |
| 2 | Remove only `Endpoint`, `HttpMethod`, `HttpStatus` from audit; preserve actor, source IP, job, correlation, request ID, and all access-event fields. |
| 3 | Copy rows with any non-null transport field before dropping columns; keep source audit rows; make `Down` restore metadata without deleting append-only access rows. |
| 4 | Run focused checks, full test project, and final diff review without touching the project DB. |

## Rulings

- Ruling: Use the approved migration path and preserve legacy transport values in `AccessEvents` — user approved no-loss removal — migration may introduce legacy access rows.
- Ruling: For copied legacy rows with nullable required labels, use `Category` as fallback `EventType` and `"Unknown"` for null `Outcome` or `ActorType` — `AccessEvent` requires these values — labels may be less precise.
- Ruling: Keep work in this isolated branch; do not merge, push, deploy, or touch the original dirty `main` checkout — user authorized isolation, not integration — user must review/integrate branch.
- Ruling: Continue with focused tests despite baseline failures — user explicitly chose refactor over baseline investigation — unrelated UI timeout causes remain unresolved.

## Baseline

- `dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --logger "console;verbosity=minimal"` timed out after 600 seconds.
- Before timeout, these unrelated tests failed with bUnit wait timeouts: `TokensEmptyStateTests.RegisteredToken_HidesEmptyStateAndDisablesAddAction` and `AdminManagementUiContractTests.ApiClientsPage_DetailsTabs_ExposeRuntimeSettingsAndDeleteConfirmation`.
- Baseline is not clean; continue only with focused verification and report this limitation.
- Focused baseline `AuditLogExportFormatterTests`: 5/5 passed.

## Task 1 evidence

- Implementer focused run: 6 expected failures, 49 passes, 55 total.
- Controller rerun with `--no-build`: 6 expected failures, 49 passes, 55 total, 4m37s. Failures are the new export-shape and absent-migration assertions.
- Controller build attempt timed out at 300 seconds while other .NET test/build sessions were active; no product-source changes occurred.
- Reviewer finding: `MigrationSafetyTests.cs` currently allows unrelated or comment-only `INSERT INTO access_events`; require target columns and SELECT source fields `Endpoint`, `HttpMethod`, and `HttpStatus` from `audit_events`.
- Task 2 refinement: `AuditEventFactory` has overloads for both records; remove HTTP mapping only from `Create(AuditRecord)`, preserve `Create(AccessRecord)` unchanged.
- Fix round 1 adds target-column and source-SELECT checks; report includes focused command/output.
- Controller rerun: `dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration" --logger "console;verbosity=minimal"` — build succeeded; 1 expected migration-not-found failure, 1 pass.
- Task 1 fix round 1 (0 addressed, 1 awaiting re-review — migration assertion strength; commits `f3d84b3`..`beba9ea`).
- Re-review round 1: NOT ADDRESSED; raw text/token checks allow `SELECT NULL AS "Endpoint"` and commented-out SQL. Revision uses executable EF migration operations and tests those false positives.
- Controller rerun after fix round 2: same focused command; build succeeded; 1 expected migration-discovery failure, 5 passes.
- Task 1 fix round 2 (0 addressed, 1 awaiting re-review — migration test validity; commits `beba9ea`..`4115609`).
- Re-review round 2: NOT ADDRESSED; `StripComments` stops at first `*/`, allowing SQL inside nested PostgreSQL comments through. Reviewer marked P2. Task 1 brief now names nested comments explicitly.
- Task 2 baseline: `AuditLogUiTests.DetailsModal_ShowsSanitizedPayload_AndTableHasNoInlinePayload` passes 1/1 with `--no-build`; the new no-HTTP-label assertions should run red before UI changes.
- Fix round 3 adds a nested PostgreSQL block-comment regression before depth tracking; report contains red/green results.
- Controller rerun after fix round 3: `dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~AuditHttpMetadataMigration" --logger "console;verbosity=minimal"` — build succeeded; 1 expected migration-discovery failure, 5 passes. `git diff --check 4115609..9cd31e4` clean.
- Re-review round 3: PASS; nested comment tracking and regression assertion verified, no new breakage.
- Task 1 complete; fixes span commits `f3d84b3`..`9cd31e4`, focused tests show 5 passes and one expected migration-discovery failure.
- Task 2 implementer red-first test failed on `HTTP method`; then focused command passed 58/58 with build.
- Controller's same build+test command timed out at 480 s; split checks passed UI 5/5 and export 53/53, then combined `--no-build` passed 58/58 in 1m53s.

## Task 3/4 evidence (merge-first order)

- User changed sequence: preserve Task 3 WIP, merge latest `origin/main`, then resume Task 3 and Task 4.
- Task 3 WIP backed up to `/tmp/opencode/task3-backup/`; stash `task3-wip-pre-main-merge` holds the four Task 3 paths. `docs/superpowers/` stayed untracked and unstaged.
- Fetched `origin/main` = `409b1a1e8c22713cddfcfd087b572956f9463d57`; merged into the topic branch as `5a0adf9511ede7ee6c8758cb80e1838bcc437594`. No conflicts.
- Reapplied stash; regenerated migration on the merged model because the stashed designer lacked merged `REALMS001` changes. New migration `20261125133337_PreserveAuditHttpMetadataInAccessEvents`; previous migration constant updated to `20261124154350_REALMS001_ExplicitProviderAndName`.
- Task 3 focused test on merged tree: 7/7 passed, 27 s.
- Task 3 commit: `83e5960a313b6fe8aff8fa87fccf10855eb82993`.
- Task 4 focused audit/migration command: 65/65 passed, 41 s.
- Task 4 full project: 1787 passed, 34 skipped, 0 failed, 1821 total, 14 m 4 s, exit 0.
- `git diff --check origin/main...HEAD` clean; no conflict markers; no project database access; no push.
- Reports: `task-3-report.md`, `task-4-report.md`.

## Task 3 review follow-up (pending verification)

- Finding: `Down` keeps copied `access_events` rows, so a later `Up` failed on `PK_access_events` when re-inserting the same IDs.
- Fix: append `ON CONFLICT ("Id") DO NOTHING` to the copy insert; existing append-only access rows stay untouched.
- Finding: rollback test did not prove the audit append-only trigger was re-enabled.
- Fix: transaction-wrapped `UPDATE audit_events` must raise `PostgresException` with SQLSTATE `P0001`; rollback prevents test-data change on unexpected success.
- Regression now migrates down then up and asserts copied rows remain intact.
- Follow-up focused test: 7/7 passed, 25 s; fixes committed after controller confirmation.
