# Job Transfer and Admin Job Details

Status: Approved for implementation. Base: `18c10e959ea00a4553ba61ba895d6d7d2b3f99bc`.

## Goal

Show interactive upload progress per file, support a removable sequential file queue, download signed output with the browser's native download manager without navigating away, and split admin job details into tabs.

## Current behavior

- `/jobs` accepts one `IBrowserFile`, displays one selected-file card, and reports only a generic upload message.
- The interactive page stores input artifacts and creates one `SigningJob` directly. The public API separately accepts one `artifact` per request and returns one job ID.
- The Download button navigates to the owner-scoped `/jobs/{jobId}/download` endpoint. The endpoint checks ownership and readiness, audits the request, and starts post-download retention.
- Admin job details place failure summary, diagnostics, lifecycle events, and audit records in one scrollable dialog. Admins cannot download output.

## Approaches

1. **Selected: sequential queue and native one-time download.** Each queued file creates its own job. Count upload bytes for UI progress. For download, mint a short-lived, owner-bound, single-use ticket and trigger a same-origin hidden download link. The browser streams the response and reports progress in its download manager.
2. **Blob download.** Fetch and buffer the complete artifact in browser memory to show in-app progress. Rejected: the configured upload limit defaults to 1 GiB and has a 4 GiB hard cap; buffering can exhaust browser memory.
3. **Reuse the existing owner-scoped download URL.** Rejected: URL remains reusable and direct navigation changes the current page address.

## Decisions

- Allow multiple selected files, but upload one at a time. Each file gets an independent `SigningJob`; no batch API or public API contract changes.
- One explicitly selected signing permission applies to the whole queue. Never preselect a permission. Reauthorize before each file is accepted.
- Show one pending-file list, not duplicate tags. Each pending row shows file name and size and can be removed before processing starts.
- During processing, show the active file name, bytes transferred, and percentage. Keep completed and failed row results visible until the user closes the dialog. A failed file is cleaned up and recorded on its row; processing continues with later files.
- Preserve current NuGet inner-artifact choices and apply them to each `.nupkg` in the queue.
- Do not cancel an active upload from the pending-row remove control. Keep the dialog open while processing.
- Mint a download ticket only after owner, job status, and output artifact checks pass. Bind it to the user and job, make it expire after two minutes, and consume it atomically on the first download request.
- Store the ticket in a short-lived `HttpOnly`, `Secure`, `SameSite=Strict` cookie scoped to the static download path. The URL and JSON response contain no ticket. The ticket alone does not authorize access; the download request still requires the interactive-user session and owner check. Do not persist or audit the ticket value.
- Use a hidden same-origin anchor with the `download` attribute and an attachment response. Do not transfer artifact bytes through Blazor interop or create a Blob. The page URL stays unchanged; browser download progress appears outside the app.
- Start download retention and record the existing artifact-download audit when the ticketed artifact request begins, not when the ticket is issued. A failed or expired download can be retried by minting another ticket.
- Keep admin output downloads disabled. Split the admin dialog into **Summary**, **Diagnostics**, **Events**, and **Audit** tabs. Preserve all current detail and audit data.

## Constraints and non-goals

- Keep owner isolation, explicit permission selection, fail-closed authorization, artifact validation, storage-capacity checks, cleanup, and download readiness gates.
- Keep the ticket store in the Web process; V1 runs one Web instance. A restart invalidates outstanding tickets, and horizontal scaling would require a shared atomic ticket store.
- Add no database schema or artifact-storage changes. Do not change the public API or add a batch endpoint.
- Do not add admin access to signed output.
- Do not run test suites under the existing build-only instruction. Update focused regression coverage and run the Web build, diff checks, and targeted static checks.

## Acceptance

- Selecting several files shows each exactly once in the pending list. Users can remove pending files before upload starts.
- Uploading reports the active file name and a percentage based on bytes read. Each successful file creates one independently visible job; one file failure does not silently discard later files.
- Download starts through the browser download manager, leaves the page URL unchanged, streams without a client-side Blob, and rejects ticket reuse, expiry, wrong owner, and non-ready jobs.
- Admin details expose the same summary, diagnostics, timeline, and audit records across four tabs. No admin download action appears.
- No database migration, direct database access, or public API contract change occurs.
