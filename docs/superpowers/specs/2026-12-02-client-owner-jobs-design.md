# Client Owner Job Visibility and Cancellation

Status: Draft for approval. Base: `b5ff96b`.

## Goal

Let an authenticated interactive user see, on `/jobs`, both their own interactive signing jobs and the jobs of non-deleted API clients they currently own. The user can inspect status and failure reason, and cancel an eligible client job. The user cannot download the client's signed artifact, approve, reject, or see administrator diagnostics.

## Why

API client ownership is accountability metadata assigned by an administrator. Today the accountable owner cannot see whether the client's signing jobs are queued, awaiting approval, failed, or ready, and cannot stop a job that should not continue. Administrators see all jobs in `/admin/jobs`, but that is an administrator surface, not an owner surface. The owner needs operational visibility and cancellation without receiving signing authority or artifact access.

## Goals

- `/jobs` lists the current user's interactive jobs plus jobs of API clients whose current `OwnerUserId` is that user.
- The list shows who owns the job, mirroring the administrator Jobs owner presentation: `You` with a `User` caption for the user's own job, or the API client name with a `Client` caption for a client job.
- The owner can open a client job's personal details: file, job ID, owner, owner type, artifact type, status, completion time, and sanitized failure reason.
- The owner can cancel an eligible client job from that detail dialog.
- Authorization is enforced server-side at query and action time, not by hiding UI controls.
- A cancellation by the owner is audited as a user action against the client-owned job, with the client ID recorded.
- Administrators keep using `/admin/jobs` for all jobs and for approve/reject.
- No database schema change and no public API change.

## Non-goals

- No signed-artifact download for client owners.
- No signed-artifact download for administrators; the existing approved rule remains: administrators do not download output.
- No approve or reject action for non-admin client owners in `/jobs`.
- No notifications for client jobs. Notifications remain limited to the user's own interactive jobs.
- No change to the administrator role's visibility in `/jobs`. Being an administrator does not make another user's jobs visible there.
- No access to administrator diagnostics, lifecycle events, audit records, signing permission IDs, certificate thumbprints, or input artifacts for client jobs.
- No historical ownership snapshot. Visibility and cancellation follow the client's current owner.

## Anti-goals

- A user sees another user's interactive job.
- A user sees or cancels a job of a client they do not own.
- A user downloads a client job's output.
- A client owner approves a job and bypasses the administrator approval gate.
- A soft-deleted client's jobs remain visible to its former owner.
- An administrator sees all jobs in the personal `/jobs` list.

## Current Behavior

- `/jobs` loads only `SigningJob.UserId == current user && ApiClientId == null`, limited to the latest 100 (`src/SealForge.Web/Components/Pages/Jobs.razor`).
- The detail query repeats the same owner predicate. The download button is shown for any `ReadyForDownload` job, but the download endpoints reject jobs with an `ApiClientId`.
- `SigningJobActions.ApplyInteractiveAsync` allows non-admin users to perform only `Cancel`, and its query matches only their own interactive jobs.
- `/admin/jobs` loads all jobs and allows an MFA-fresh administrator to approve, reject, or cancel.
- The contract currently states that client ownership grants no access or signing authority (`docs/signing-permissions-design.md`, project contract).

## Approaches

1. **Selected: current-owner read and cancel on `/jobs`.** Reuse the existing personal Jobs page and detail dialog. Add client-owned jobs to the same list, label their owner, hide download and approval actions, and extend the existing cancel authorization to a client's current owner.
2. **Separate owner "Client Jobs" page.** Rejected: it duplicates the Jobs surface, list filters, polling, and detail dialog for the same user need. The request is one Jobs screen.
3. **Explicit per-client job-viewer grant.** Rejected for this change: it adds a new authorization model and administration UI. Ownership is already an administrator-assigned accountability relationship. This approach remains the right path if artifact download is ever requested.
4. **Full owner control including download and approve/reject.** Rejected: approval would bypass the administrator approval gate, and download would grant artifact confidentiality access to a principal that has no signing permission.

## Detailed Design

### Visibility predicate

Define one shared query helper for interactive-user visibility:

```csharp
// Conceptual predicate, not final syntax.
jobs.Where(job =>
    (job.UserId == userId && job.ApiClientId == null) ||
    (job.UserId == null && job.ApiClientId != null &&
     db.ApiClients.Any(client =>
         client.Id == job.ApiClientId &&
         client.OwnerUserId == userId &&
         client.DeletedAt == null)));
```

Rules:

- `UserId` jobs remain visible only to that user.
- `ApiClientId` jobs are visible only while the client is not soft-deleted and its current `OwnerUserId` equals the user.
- A client that is disabled or expired but not deleted remains visible; its existing jobs and cancellations are still operable.
- A soft-deleted client's jobs are hidden from the owner. Administrators retain them in `/admin/jobs` with the existing "Show deleted" filter.
- Ownership transfer takes effect immediately. The previous owner loses access; the new owner gains visibility, including historical client jobs. This is accepted because owner assignment is an audited administrator action and this change grants no signing authority or artifact access.

The helper is used by the list query, the detail query, and the non-admin cancel query. Do not copy the predicate into three separate implementations.

### Jobs list

- Load owned clients once per refresh: `Id`, `Name`, where `OwnerUserId == current user` and `DeletedAt == null`.
- Load two bounded sets sequentially on the page-scoped `SealForgeDbContext` (never run parallel EF queries on the same context):
  - The user's own interactive jobs, latest 100.
  - The owned clients' jobs, latest 100.
- Merge, remove duplicates by job ID, sort by `CreatedAt` descending, then `Id` descending.
- Two separate caps prevent a busy API client from pushing the user's own jobs out of the list.
- Add an `Owner` column modeled on `/admin/jobs`. For an interactive job, show `You` with a muted `User` caption. For a client job, show the client name with a muted `Client` caption. If the client name cannot be resolved, use `Client` as the name.
- Search matches file name, job ID, and owner/client name.
- The status filter and pager remain unchanged.
- Update the page explanation to say that the page shows the user's own jobs and jobs from API clients they own.
- Update the empty state to cover the combined list.
- Keep the existing 2-second polling and stale-response version guard.

### Job details

- The detail query uses the shared visibility predicate.
- Keep the loaded `SigningJob` ownership information in page fields. Do not add owner fields to the public `SigningJobStatusResponse`.
- Add an `Owner` detail field (`You` or the client name) and an `Owner type` detail field (`User` or `Client`). Keep them brief; do not add a second owner panel or repeat certificate details.
- `_canCancelJob` is true when the visible job has `CanCancel` (`Created`, `Queued`, `PendingApproval`, `AwaitingPin`, or `BlockedByTokenState`, and not leased), regardless of whether it is the user's own job or an owned client's job.
- `_canDownloadJob` is true only for an interactive job where `UserId == current user` and `ApiClientId == null`.
- Show the Download button only when `_canDownloadJob` and the status is `ReadyForDownload`.
- For an owned client job that is `ReadyForDownload`, show a short note: signed output is available to the API client that submitted the job.
- Do not show Approve or Reject in `/jobs`.
- Do not expose administrator diagnostics, events, audit records, signing permission IDs, certificate thumbprints, or failure detail.
- A client job that is no longer visible (owner changed, client deleted) uses the existing "This job is no longer available to your account." path.

### Cancel authorization

Extend `SigningJobActions.ApplyAsync` so the non-admin interactive path uses the shared visibility predicate and still permits only `Cancel`. Existing rules remain:

- Non-admin interactive users cannot approve or reject.
- Administrators can cancel, approve, or reject through the existing administrator path.
- API clients can cancel only their own jobs.

Authorization is re-evaluated against current database state when the action runs. If the client was deleted or ownership changed after the page loaded, the action returns `NotFound` and does not mutate the job.

No additional MFA requirement is added for an owner cancelling an owned client's job; it uses the same interactive session and re-authorization boundary as cancelling one's own job. This applies to an administrator who also owns the client: `/jobs` stays the owner surface, so a cancel there is an owner action with no fresh MFA and actor type `User`. Approve and reject remain administrator actions and stay in `/admin/jobs` with the existing fresh-MFA requirement.

Audit:

- Actor type remains `User`; actor user ID is the owner's user ID.
- Event remains `JobCancelled`.
- The job ID and client correlation ID are recorded as today.
- When the cancelled job belongs to an API client, record the client ID in the sanitized audit data as the principal on whose behalf the user acted. Do not record the user as the API client.

Concurrency: the job status remains the concurrency token. A worker lease and a cancellation still cannot both commit. Ownership changes are not part of the job concurrency token; the action-time re-check is the boundary. No extra transaction or row lock is added. A client delete or ownership transfer that commits between the authorization read and the cancel write is a residual race, accepted because owner assignment and client deletion are rare audited administrator actions and the window is milliseconds.

### Download endpoints

No behavior change:

- `/jobs/{jobId}/download-ticket` and `/jobs/{jobId}/download` continue to require `UserId == current user && ApiClientId == null`.
- Client jobs return not found to the interactive download path.
- The UI hides the button for client jobs so the user does not hit a dead end.
- Add regression coverage that an owner of the client cannot mint a ticket or download the client's output.

### Administrator behavior

`/admin/jobs` is unchanged. An administrator who also owns a client can approve or reject that client's jobs in `/admin/jobs`; `/jobs` does not gain Approve or Reject. The administrator detail dialog continues to have no download action.

### Notifications

Unchanged. `/jobs` polling shows client job status while the page is open. Client job completion does not create a notification for the owner in this change.

## Contract and Documentation Updates

- Update `docs/signing-permissions-design.md`: ownership still grants no signing authority; it now grants read and cancel visibility over the client's jobs, but not artifact download or approval.
- Update `docs/operations.md` Jobs description to mention owned client jobs.
- Update the project contract ownership rule (`SealForge-project-contract.md`) to state the same boundary. This is a deliberate, user-approved contract change; do not leave the old "grants no access" wording in place.
- Do not change `docs/api.md`; API scope and ownership behavior are unchanged.

## Tests

Focused coverage:

- `UserJobsUiTests`
  - Own interactive jobs and owned client jobs appear.
  - Another user's interactive jobs and another client's jobs do not appear.
  - The existing theory that administrators do not see foreign jobs in `/jobs` still passes.
  - Owner labels show `You`/`User` and the client name/`Client`.
  - A client job detail shows status and failure reason, hides Download, and shows no Approve/Reject.
  - A soft-deleted client's jobs are hidden.
- `SigningJobActionsTests`
  - The owner can cancel an owned client's queued job.
  - The owner cannot cancel another client's job or another user's job.
  - The owner cannot approve or reject a client job as a non-admin.
  - A soft-deleted client's job cannot be cancelled by the former owner.
  - An owner's cancellation records a `JobCancelled` audit event with the user as actor and the client ID in sanitized data.
  - An MFA-fresh administrator can still approve an owned client's `PendingApproval` job through the administrator path.
- `JobDownloadEndpointIntegrationTests` / `JobDownloadEndpointContractTests`
  - The owner of a client cannot mint a download ticket for that client's job.
  - The owner cannot download the client's output.
- Build and regression:
  - Web build: 0 warnings, 0 errors.
  - Focused UI, action, and download tests pass.
  - No new database migration and no direct PostgreSQL access.

## Acceptance

- `/jobs` shows the user's own jobs and jobs from non-deleted clients they currently own, each labeled by owner and owner type.
- A client job's detail shows the same personal fields as an own job, with no administrator diagnostics and no download action.
- The owner can cancel an eligible client job; the client and the user's own jobs remain isolated.
- The owner cannot download, approve, or reject a client job.
- An administrator can still approve or reject a client job in `/admin/jobs`.
- A soft-deleted client's jobs are not visible or actionable to the former owner.
- The page's loading, empty, filter, and polling behavior remains intact.
- Visual acceptance of the updated Jobs surface is performed by the user.

## Risks and Mitigations

- **Metadata confidentiality:** the owner sees file names, status, and sanitized failure reasons. This is the intended accountability visibility. Artifact content and administrator diagnostics remain hidden.
- **Cancellation is a denial action:** only currently cancellable jobs are affected, status concurrency protects worker races, and every cancellation is audited.
- **Owner reassignment exposes history:** accepted for metadata and cancellation only. No artifact access. The administrator assignment action is audited.
- **Authorization drift:** one shared visibility predicate is used by list, detail, and action, with negative tests for foreign users, foreign clients, deleted clients, and download.
- **List starvation:** separate 100-job caps for own and client jobs keep both visible.
