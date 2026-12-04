# Searchable principals, Health, and display time zone

## Outcome

Implement the approved design in `docs/archive/superpowers/specs/2026-11-30-searchable-principals-health-timezone-permissions-design.md`.
The Turkish design copy is `docs/archive/superpowers/specs/2026-11-30-searchable-principals-health-timezone-permissions-design.tr.md`.

Use one application-wide IANA time zone for user-visible UI and export timestamps. Keep persisted and raw API timestamps in UTC. Name exported timestamp field `OccurredAt` and include its offset. Improve Health status presentation, make user/client selection searchable, and simplify Signing Permission creation.

## Exclusions

- No time-zone environment variable or time-zone-specific TUI UI.
- No database schema migration or direct database access.
- No per-user time-zone preferences or multi-token support.
- No VM deployment.

## Global constraints

- Work directly on the approved local `main`; do not create branches or worktrees.
- Maximum two coding agents: `@free-coding` and `@free-fast`. Agents edit assigned product-code files only. They do not write tests, run tests/builds, commit, or dispatch other agents.
- Keep all test/build execution until every implementation task is complete. Main session owns all tests and builds.
- Add `[skip ci]` to the final commit, push `main`, and verify the exact remote SHA.
- Do not remove existing unrelated branches or worktrees. This task must create none.
- Do not deploy to the VM.

## Tasks

### Task 1: Add application-wide time-zone configuration and conversion

Files likely touched:

- `src/SealForge.Application/RuntimeConfigurationDefaults.cs`
- `src/SealForge.Infrastructure/Services/RuntimeConfigurationService.cs`
- `src/SealForge.Web/Components/Pages/Admin/Settings/Index.razor`
- `src/SealForge.Web/Program.cs`
- A focused formatter/service under `src/SealForge.Web/Services/`
- Existing timestamp-rendering components across `src/SealForge.Web/Components/`
- `src/SealForge.Application/Services/AuditLogExportFormatter.cs`
- Audit export endpoint and query callers

Add a validated IANA zone runtime key with `UTC` fallback. Runtime Settings saves the selected zone to the existing runtime configuration table and updates display immediately. Do not add an environment variable or schema migration.

Use one formatter for every user-visible timestamp, including Dashboard, Jobs, Health, admin details, audit views, and audit exports. Include offsets in exported timestamps. Keep raw APIs and machine logs UTC.

Interpret zone-less user input in the configured application zone, then convert it to UTC before persistence. Date-only values use midnight at the start of the local date. Convert audit date-range boundaries from local calendar days to UTC. Reject nonexistent DST local times; resolve ambiguous DST times using the standard-time offset.

### Task 2: Update Health presentation

Files likely touched:

- `src/SealForge.Web/Components/Pages/Admin/Health/Index.razor`
- `src/SealForge.Web/Components/Pages/Admin/Health/HealthCardDetailsDialog.razor`
- `src/SealForge.Web/Components/Pages/Dashboard.razor`
- `src/SealForge.Web/wwwroot/app.css`

Remove `Platform health` and `Signing readiness` section headings while keeping card labels. Normalize reported badge labels to `Healthy`, `Warning`, and `Unhealthy`; preserve `Not reported` where data is absent. Move `Last checked` into the descriptive text. Use title case for Health dialog titles. Dashboard shows the worst live health-check status and does not merge admin-only Health warnings.

### Task 3: Simplify Signing Permission creation — `@free-coding`

Assigned product-code file:

- `src/SealForge.Web/Components/Pages/Admin/SigningAssignments/Index.razor`

Replace separate principal radios/selects with one searchable, type-labeled autocomplete. Use usernames from active identities across all realms. Preserve the existing persisted permission name but generate it from principal and certificate during creation. Add a disabled single-token selector and token-scoped certificate selection. Show a warning and disable Create when no usable token/certificate exists. Keep stale selections editable and keep Enabled control only on edit.

No test edits, test/build commands, commits, or additional subagents.

### Task 4: Make Client owner selection searchable — `@free-fast`

Assigned product-code file:

- `src/SealForge.Web/Components/Pages/Admin/ApiClients/Index.razor`

Use searchable owner controls in Create Client and Client Details. Resolve owner usernames from active identities across realms. Keep existing owner filter behavior. Do not label an owner username as a client username; `ApiClient` has no username field.

Start this task after Task 1 finishes because Task 1 also updates timestamps in this file.

No test edits, test/build commands, commits, or additional subagents.

### Task 5: Review agent changes and update tests

Main session reviews each agent's actual diff and checks scope, required states, accessibility, and existing validation. Update/add tests for:

- Runtime setting validation, precedence, and display conversion
- Zone-less input conversion and date-only/local-day boundaries
- Audit view/export timestamps and offsets
- Health headings, badges, dashboard aggregate, and dialog titles
- Searchable owner and principal selections across realms
- Signing Permission token/certificate warnings, generated name, and edit behavior

Do not run build or tests before all code edits are complete.

### Task 6: Final verification and delivery

After all code and test edits:

1. Run focused tests for runtime configuration, audit exports/queries, Health dashboard, Signing Permission UI, Client UI, and action-lock contracts.
2. Run `dotnet restore`, `dotnet build`, and `dotnet test` as documented in `docs/testing.md`. Full verification requires Docker.
3. Run `git diff --check` and review the final diff.
4. Commit the complete task on local `main` with `[skip ci]`.
5. Push `main`; verify remote `origin/main` equals the local commit SHA.
6. Verify clean local status and confirm no task-created branches or worktrees remain.
7. Report CI as skipped/not run. Do not deploy to the VM.

## Risks

- A wrong administrator-selected zone changes display and interpretation of future zone-less input; stored instants remain UTC.
- Audit export timestamp fields are user-facing and will become configured-zone timestamps with explicit offsets.
- Full test verification is not valid without Docker. `scripts/verify_full_suite.py` is absent; use commands in `docs/testing.md`.
