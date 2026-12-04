# Client Owner Job Visibility and Cancellation — Implementation Plan

Status: Ready for execution after design approval. Design: `docs/archive/superpowers/specs/2026-12-02-client-owner-jobs-design.md`. Base: `b5ff96b`.

## Outcome

`/jobs` shows the current user's own interactive signing jobs and jobs of non-deleted API clients they currently own. The owner can inspect status and sanitized failure reason and can cancel an eligible client job. The owner cannot download the client's signed artifact, approve, reject, or see administrator diagnostics. Administrators keep using `/admin/jobs` for all jobs and approve/reject.

Explicit exclusions:

- No client or admin artifact download.
- No owner approve/reject.
- No notifications for client jobs.
- No database schema change, migration, direct PostgreSQL access, or public API change.
- No administrator visibility expansion in `/jobs`.

## Tasks

### Task 1: Add the shared interactive visibility predicate

Files:

- New: `src/SealForge.Web/Services/SigningJobAccess.cs`
- New: `tests/SealForge.Tests/SigningJobAccessTests.cs`
- Reference: `src/SealForge.Web/Services/SigningJobActions.cs`
- Reference: `src/SealForge.Web/Components/Pages/Jobs.razor`

Change:

- Add one query helper that accepts `IQueryable<SigningJob>`, `SealForgeDbContext`, and the interactive user ID.
- Match an interactive job only when `UserId == userId && ApiClientId == null`.
- Match a client job only when `UserId == null && ApiClientId != null` and the referenced client has `OwnerUserId == userId && DeletedAt == null`.
- Keep the helper composable; do not execute the query inside it.
- Document the security boundary in one short comment.

Tests to add first (RED):

- Own interactive job is visible.
- Owned, non-deleted client job is visible.
- Another user's interactive job is not visible.
- Another user's client job is not visible.
- A soft-deleted owned client's job is not visible.
- A job with neither owner, or with ambiguous ownership data, is not visible.

Check:

- Watch the new tests fail before the helper exists.
- After the helper, run the focused `SigningJobAccessTests` suite, then `dotnet build src/SealForge.Web/SealForge.Web.csproj --no-restore` with 0 warnings and 0 errors.

### Task 2: Allow the client owner to cancel, with audit

Files:

- `src/SealForge.Web/Services/SigningJobActions.cs`
- `tests/SealForge.Tests/SigningJobActionsTests.cs`

Change:

- In `ApplyAsync`, for `actorType == User`, replace the self-only job filter with the shared visibility helper.
- Do not change the administrator or API-client query paths.
- Keep the existing non-admin rule that only `Cancel` is allowed.
- When the cancelled job has an `ApiClientId`, include that client ID in the sanitized audit data as the principal on behalf of which the user acted. Keep the actor type `User` and actor user ID as the owner.
- Preserve the existing `DbUpdateConcurrencyException` conflict handling.

Tests to add:

- Owner cancels an owned client's queued job; status becomes `Cancelled`.
- Owner cannot cancel a foreign client's job.
- Owner cannot cancel another user's interactive job.
- Owner cannot cancel a soft-deleted client's job.
- Non-admin owner cannot approve or reject a client job.
- Cancellation audit has `ActorUserId == owner`, `EventType == JobCancelled`, and the client ID in sanitized data.
- A fresh-MFA administrator can still approve an owned client's `PendingApproval` job through the administrator path.

Check:

- Run the focused `SigningJobActionsTests` suite.
- Assert no migration or schema change is required.

### Task 3: Show own and owned-client jobs on `/jobs`

Files:

- `src/SealForge.Web/Components/Pages/Jobs.razor`
- `tests/SealForge.Tests/UserJobsUiTests.cs`

Change:

- Load the current user's non-deleted owned clients (`Id`, `Name`) once per refresh.
- Load the user's own interactive jobs, latest 100.
- Load the owned clients' jobs, latest 100, using the shared predicate.
- Merge, deduplicate by job ID, sort by `CreatedAt` then `Id` descending.
- Add an `Owner` column modeled on `/admin/jobs`: `You` plus a muted `User` caption for interactive jobs, or the client name plus a muted `Client` caption for client jobs.
- Include owner/client name in the client-side search.
- Update the page explanation and empty-state text to describe the combined list.
- Keep the existing 2-second polling, load version guard, status filter, and pager.
- Keep the owner-name fallback `Client` if a name cannot be resolved.
- Do not run parallel EF queries on the same `SealForgeDbContext`.

Tests to add:

- Own job and owned client job both appear.
- Another user's job and a foreign client's job do not appear.
- The existing admin theory still proves `/jobs` does not become an all-jobs view.
- Owner labels show `You`/`User` and the client name/`Client`.
- A soft-deleted client's jobs are hidden.
- Search finds a job by client name.

Check:

- Run the focused `UserJobsUiTests` suite.
- Verify the list still renders with no client rows.

### Task 4: Gate detail actions for client jobs

Files:

- `src/SealForge.Web/Components/Pages/Jobs.razor`
- `tests/SealForge.Tests/UserJobsUiTests.cs`

Change:

- Use the shared visibility predicate for the detail query.
- Keep the loaded job's ownership flags in page fields; do not extend `SigningJobStatusResponse`.
- Add brief `Owner` and `Owner type` detail fields, matching the list labels.
- Show `Cancel job` when the visible job has `CanCancel`, for both own and client jobs.
- Show `Download` only for an interactive job (`UserId == current user`, `ApiClientId == null`) in `ReadyForDownload`.
- For an owned client job in `ReadyForDownload`, show a short note that signed output is available to the API client.
- Keep Approve/Reject absent from `/jobs`.
- Keep administrator diagnostics, events, audit records, permission IDs, certificate thumbprints, and failure detail absent.
- Reset the new ownership/owner fields when the detail load fails or the dialog closes.

Tests to add:

- A client job detail shows file, status, and sanitized failure reason.
- The client job detail has no Download, Approve, or Reject button.
- A ready client job detail shows the client-output note instead of Download.
- A cancellable client job shows Cancel job and completes cancellation.
- A stale client ownership change closes the detail with the existing unavailable message.

Check:

- Run the focused `UserJobsUiTests` suite.
- Confirm the existing own-job download test still shows Download.

### Task 5: Add download-isolation regression coverage

Files:

- `tests/SealForge.Tests/JobDownloadEndpointIntegrationTests.cs`
- `tests/SealForge.Tests/JobDownloadEndpointContractTests.cs` if a source contract assertion is useful

Change:

- No production endpoint change.
- Add a ready client job owned by the current user's client.
- Assert the owner cannot mint a download ticket and cannot download the output.
- Assert the existing interactive owner download still works.

Check:

- Run the focused download endpoint tests.
- Confirm the endpoint still checks `UserId` and `ApiClientId == null`.

### Task 6: Update the contract and operator documentation

Files:

- `docs/signing-permissions-design.md`
- `docs/operations.md`
- `/home/semih/.local/share/opencode/project-context/SealForge/SealForge-project-contract.md`

Change:

- State that client ownership still grants no signing authority, no artifact download, and no approve/reject.
- State that ownership grants read and cancel visibility over the client's jobs on `/jobs`.
- Update the operations Jobs description to mention owned client jobs.
- Update the project contract ownership rule to match. This is the approved contract change; remove the old absolute "grants no access" wording and replace it with the precise boundary.

Check:

- Search the docs for stale "only own jobs" wording.
- Confirm the API reference still describes API behavior unchanged.

### Task 7: Verify, commit, deploy

Pre-commit checks:

- Review the final diff for owner isolation, download isolation, audit attribution, and no admin visibility expansion.
- `git status --short --branch`
- `dotnet build src/SealForge.Web/SealForge.Web.csproj --no-restore`
- Focused test run: `UserJobsUiTests`, `SigningJobActionsTests`, `JobDownloadEndpointIntegrationTests`.
- Run the broader relevant UI/admin regression filter if time allows; report real skips and environment failures.
- No database migration. Do not start PostgreSQL, seed, reset, or run SQL.

Commit and source state:

- Commit with a conventional message, for example `feat(jobs): show owned client jobs to their owner`.
- Before pushing, inspect `origin/main..main`. The checkout is currently one commit ahead of origin (`b5ff96b`). Confirm that commit is intended for origin before pushing; if ownership/intent is unclear, stop and ask the user.
- Push only the exact verified `main` head. Read back `git ls-remote origin refs/heads/main` and record the SHA.

Deploy:

- Follow `SealForge-vm-deployment.md`.
- Verify local and VM branch/HEAD/status; preserve host-local untracked `NuGet.Config` files.
- Read the running Web image ID before build.
- Build and recreate only `sealforge-web`.
- No new migration, no PostgreSQL access.
- Verify `/login` and `/health`, `docker ps`, and Worker `/usr/lib/pkcs11` read-only mount.
- Check the deployed assembly for the new UI strings in UTF-16LE.
- Run post-deploy cleanup per the standing rule.
- Report the commit SHA, test evidence, image IDs, HTTP/artifact checks, and the limits of the verification. Visual acceptance remains with the user.

## Risks

- Owner reassignment immediately changes visibility, including historical metadata. Accepted; no artifact access is granted.
- Cancellation by an owner can deny a client's signing job. Mitigated by current owner check, cancellability gate, status concurrency token, and audit.
- A missed download guard would expose client output. Covered by UI tests and endpoint regression tests; no endpoint behavior change.
- A duplicated visibility predicate could drift. One shared helper is required; list, detail, and action must use it.
- The unpushed `b5ff96b` commit must not be pushed blindly with this work. Inspect and ask if unclear.

## Acceptance

- `/jobs` shows own and owned-client jobs with owner and owner-type labels.
- Client detail has no download or approval actions; cancellation works for eligible jobs.
- Foreign users, foreign clients, and deleted clients are isolated.
- Owner cancellation is audited correctly.
- Administrators still approve/reject in `/admin/jobs`.
- Build and focused tests pass; no DB migration.
- Deployment verification is reported; user performs visual acceptance.
