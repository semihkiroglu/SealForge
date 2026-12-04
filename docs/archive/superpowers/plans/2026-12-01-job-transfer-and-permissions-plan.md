# Job Transfer and Permission Display — Implementation Plan

## Outcome and exclusions

Implement the two approved designs:

- Add a removable, sequential multi-file upload queue with byte-based progress. Each file creates its own interactive signing job.
- Use a short-lived, owner-bound, single-use ticket for browser-native output downloads. Keep the page URL unchanged and leave transfer progress to the browser.
- Split admin job details into Summary, Diagnostics, Events, and Audit tabs.
- Replace redundant permission-name displays with principal and certificate relationships.

Do not change database schema/data, public API response contracts, batch API behavior, signing authorization, or admin output access. Do not run test suites under the existing build-only instruction.

## Ordered tasks

### Task 1: Add atomic one-time download ticket storage

Files: new `src/SealForge.Web/Services/JobDownloadTicketStore.cs`, `src/SealForge.Web/Program.cs`, focused tests in `tests/SealForge.Tests`.

- Store one random ticket per owner/job pair for two minutes. A new ticket replaces the earlier one for that pair.
- Consume it atomically once; reject unknown, expired, reused, mismatched-owner, or mismatched-job tickets.
- Keep ticket state process-local. Restart invalidates tickets; V1 uses one Web instance.
- Add focused store coverage for expiry, binding, and concurrent replay.

Check: build Web and inspect the store/tests. Do not run tests.

### Task 2: Replace direct download navigation

Files: `src/SealForge.Web/Program.cs`, `src/SealForge.Web/Components/Pages/Jobs.razor`, `src/SealForge.Web/wwwroot/app.js`, endpoint tests.

- Add an owner-authorized ticket-issue endpoint that sets a path-scoped `HttpOnly` cookie, plus a static-path artifact stream endpoint that atomically consumes it.
- Keep the ticket out of the URL, JSON response, and audit metadata. Require the existing interactive session and owner check in addition to the cookie.
- Preserve readiness, artifact existence, owner, audit, and post-download retention checks. The legacy owner-only route must not bypass ticket consumption.
- Use a hidden same-origin anchor with `download`; never buffer output into a Blob or pass artifact bytes through Blazor interop.
- Show a useful error if ticket creation or download initiation fails. A retry requests a fresh ticket.

Check: build Web; inspect endpoint authorization and verify only one-use links can stream interactive artifacts.

### Task 3: Add the per-file upload queue and progress

Files: `src/SealForge.Web/Components/Pages/Jobs.razor`, focused UI/stream tests.

- Allow multiple files and show each once in the pending list with its name and size. Remove only pending items.
- Preserve explicit permission selection and current NuGet options. Apply the selected permission to the batch and NuGet options to each package.
- Upload sequentially. Count bytes read and show the active filename, transferred bytes, and percentage.
- Create one job per valid file. Clean up failed inputs, report per-file outcomes, continue with later files, and refresh the jobs list.

Check: build Web; inspect progress calculations, per-file cleanup, and fail-closed authorization paths.

### Task 4: Split admin job details into tabs

Files: `src/SealForge.Web/Components/Pages/Admin/Jobs/SigningJobDetailsDialog.razor`, `tests/SealForge.Tests/AdminJobsDetailsUiContractTests.cs`, `tests/SealForge.Tests/ModalLayoutTests.cs`.

- Move existing summary, diagnostic detail, lifecycle timeline, and audit table into the four approved tabs.
- Keep the dialog close behavior and all existing data. Add no admin download action.

Check: build Web; inspect all four panels and close behavior.

### Task 5: Simplify permission displays without changing stored names

Files: `src/SealForge.Web/Components/Pages/Admin/SigningAssignments/Index.razor`, `src/SealForge.Web/Components/Pages/Admin/Users/Index.razor`, `src/SealForge.Web/Components/Pages/Admin/ApiClients/Index.razor`, `src/SealForge.Web/Components/Pages/Jobs.razor`, related UI contract tests.

- Show principal and type/assignment ID as primary/muted text in the admin list.
- Show certificate label and full muted monospace thumbprint in the admin list, user/client details, and job permission selector.
- Preserve explicit selection, filters, enabled state, actions, and stored-name search. Add certificate label/thumbprint search.
- Leave `SigningAssignment.Name`, API output, and database unchanged.

Check: build Web; inspect search, no-default selection, and every visible name consumer.

### Task 6: Verify and deliver

- Run `git diff --check` and the Web build with zero warnings/errors.
- Do not run tests. Add/update focused regression tests, but report that they were not executed.
- Inspect the final diff for owner isolation, one-use ticket replay, download readiness, queue cleanup, permission selection, no DB/API changes, and admin download absence.
- Follow the SealForge deployment contract only after local verification. No migration or database access is required.

## Risks and rollback

- Ticket storage is process-local. Outstanding links expire on Web restart; a user can mint a new ticket. Horizontal scaling needs shared atomic storage.
- Native browser downloads do not show in-app byte progress. The browser download manager owns that progress UI.
- The approved change does not alter database values or schema. Rollback requires only reverting the Web source/image.
