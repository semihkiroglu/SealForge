# NUPKG inner-file signing: exact paths and a package wizard

Date: 2026-12-11
Status: approved for planning
Owner: SealForge

## Intent

Sign only the package-internal `.exe`/`.dll` files the operator intends to
sign. A normal NuGet package contains publisher-signed dependencies; those
must keep their existing Authenticode signatures. SealForge must never append
a second signature or replace the publisher's signature.

The Web UI must let an operator inspect the package contents and choose files.
API clients must be able to submit exact package paths directly. Glob patterns
and a server-side package-inspection API are explicitly out of scope.

## Goals

- Add exact package-path selection for inner signing.
- Keep the existing extension-based selection working, but preserve files that
  are already Authenticode-signed instead of failing the whole job.
- Reject an exact selection that contains an already-signed file.
- Show a two-step wizard for `.nupkg` jobs; keep every other artifact type on
  the existing single-step flow.
- Preserve all non-selected package entries byte-for-byte.
- Sign the inner files first, rebuild the package, then sign the package.

## Non-goals

- Glob or wildcard selectors.
- A public package-inspection endpoint.
- Signing a file that already has a signature.
- Stripping or replacing publisher signatures.
- Per-file signer metadata or publisher trust validation.
- Changing package-only signing, authorization, approval, PIN, timestamp, or
  download flows.

## Selection model

A NuGet job has exactly one inner-selection mode:

1. **Package-only** — no inner selection.
2. **Extensions** — legacy `innerExtensions` selection. Every matching
   `.exe`/`.dll` is a candidate. Already-signed candidates are preserved;
   unsigned candidates are signed. If no unsigned candidate remains, fail with
   `NUPKG_INNER_NONE_UNSIGNED`.
3. **Entries** — exact package-relative ZIP paths. Every selected entry must
   exist, must be `.exe` or `.dll`, and must be unsigned. A signed selected
   entry fails with `NUPKG_INNER_ALREADY_SIGNED`. No silent skipping.

`innerExtensions` and `innerEntries` are mutually exclusive. Omitting both
keeps package-only signing.

### Entry path rules

- Full ZIP entry name, e.g. `lib/net8.0/MyCompany.Tool.dll`.
- Forward slashes only; no leading slash, backslash, control character, empty
  segment, `.` or `..`.
- Case-sensitive match against the ZIP entry name.
- File entry only, not a directory entry.
- `.exe` and `.dll` only.
- At most 64 exact entries.
- Duplicate requested paths are rejected. The archive-wide
  case-insensitive path-collision check remains in force.

Extension mode applies the existing candidate limit: if more than 64
`.exe`/`.dll` entries match, the job fails with
`NUPKG_INNER_LIMIT_EXCEEDED` before any signing. Exact mode inspects and signs
only the requested entries, so a package with many other binaries can still be
used from the API with up to 64 exact paths. The Web UI blocks inner selection
for a package with more than 64 candidates and offers package-only signing.

## API contract

### Request

Existing field remains:

```text
innerExtensions=.exe
innerExtensions=.dll
```

New field:

```text
innerEntries=lib/net8.0/MyCompany.Tool.dll
innerEntries=tools/net8.0/any/MyTool.exe
```

Rules:

- `innerEntries` is valid only for `.nupkg`.
- Both selectors in one request return `400 Bad Request`.
- An invalid path shape, unsupported extension, duplicate path, or more than
  64 entries returns `400 Bad Request` before the job is queued.
- Missing archive entries and signature conflicts are detected by the worker
  after submission; these remain asynchronous failures, as today.

### Response

`SigningJobStatusResponse` keeps `innerExtensions` and adds `innerEntries`.
A non-empty `innerEntries` list identifies exact mode; otherwise a non-zero
`innerExtensions` list identifies extension mode. Package-only returns both as
empty lists.

No new policy flag is added. Extension mode always preserves signed files.
Exact mode is always strict.

### Error codes

- `NUPKG_INNER_ALREADY_SIGNED` — an exact selected entry has a signature.
- `NUPKG_INNER_NONE_UNSIGNED` — extension mode found no unsigned candidate.
- Existing codes remain unchanged: `NUPKG_ALREADY_SIGNED`,
  `NUPKG_INNER_NONE_FOUND`, `NUPKG_INNER_MISSING_ENTRY`,
  `NUPKG_INNER_INVALID_PE`, `NUPKG_INNER_UNSAFE_ENTRY`,
  `NUPKG_INNER_DUPLICATE_ENTRY`, `NUPKG_INNER_LIMIT_EXCEEDED`,
  `NUPKG_INNER_INVALID_ARCHIVE`, `NUPKG_INNER_TIMEOUT`,
  `NUPKG_INNER_FAILED`.

## Preflight and worker behavior

`NupkgInnerSigningPreflight` returns:

- selected entries to sign,
- already-signed entries preserved in extension mode,
- the usual failure for exact mode when a selected entry is signed.

Zero-candidate semantics are distinct:

- No `.exe`/`.dll` matches at all → `NUPKG_INNER_NONE_FOUND`.
- Candidates match but every one is already signed → `NUPKG_INNER_NONE_UNSIGNED`.

The UI inspection result classifies each candidate as:

- `Signable` — unsigned, valid PE, within the per-file limit.
- `AlreadySigned` — has certificate-table data; disabled and preserved.
- `InvalidPe` — not a valid Windows executable; disabled with a reason.
- `TooLarge` — exceeds the per-file inner-signing limit; disabled with a
  reason.

Only `Signable` rows are selectable. This prevents the wizard's default
selection from producing a job that is guaranteed to fail in the worker.

The preflight already:
- validates ZIP metadata, entry paths, duplicate aliases, and limits,
- rejects already-signed packages,
- verifies each selected entry is a PE,
- checks each selected entry's certificate table.

Only the certificate-table presence check is used. SealForge makes no claim
about the validity, chain, timestamp, or revocation of a preserved publisher
signature.

`NupkgInnerPackageWorkspace` receives only the selected unsigned entries. The
rebuild step copies every unselected entry from the original package unchanged.
Only selected entries are signed, timestamped, and verified against the
authorized certificate. The outer package is signed last, as today.

The stale-processing recovery path must delete the inner workspace when either
`NupkgInnerArtifactTypes != 0` or `NupkgInnerEntries` is non-empty.

## Persistence

Add a nullable/empty `NupkgInnerEntries` column to `signing_jobs`, stored as
JSON text. The existing `NupkgInnerArtifactTypes` column remains for extension
mode. Existing rows read as package-only.

The domain method for exact selection is immutable after enqueue, mirroring
`SelectNupkgInnerArtifacts`. The two selectors cannot both be set on one job.

## Web UI wizard

The New Job modal keeps its current single-step form when no `.nupkg` is
selected. `.exe`, `.dll`, and `.msi` behave exactly as today.

When at least one `.nupkg` is selected, the modal uses the existing
`MudStepper` shell and shows two steps.

### Step 1 — Setup

- Signing permission.
- Artifact selection and upload queue.
- The primary action is **Next**.
- Next performs permission revalidation, uploads and detects every queued
  file, and inspects each `.nupkg`.
- No signing job is created yet.
- On upload or inspection failure, remain on step 1 or show the failure in the
  affected package card; do not queue a partial job.

### Step 2 — Package contents

- One card per `.nupkg`.
- Every `.exe`/`.dll` entry is listed with its path and size.
- `Signable` entries are selectable and checked by default.
- `AlreadySigned` entries are disabled and labeled as preserved with their
  publisher signature untouched.
- `InvalidPe` and `TooLarge` entries are disabled with the rejection reason.
- Per-card actions: **Select all unsigned** and **None**.
- If a card has no unsigned entries, it explains that the package can only be
  signed as a package.
- If a card has more than 64 candidates, inner selection is blocked and only
  package-only signing is offered. This matches the worker limit and avoids an
  invalid default selection.
- If no entries are selected for a package, that package is signed
  package-only.
- The primary action is **Sign**.

Multiple packages are supported with one card each. A mixed queue (for example
one `.exe` and one `.nupkg`) is supported: non-package files prepared in step 1
are submitted with the same final action.

### Back and final commit

- Back from step 2 is allowed.
- Prepared uploads and selections are kept while the permission and file queue
  remain unchanged.
- Changing the permission or file queue on step 1 deletes every prepared input
  artifact and clears inspections; the next **Next** prepares them again.
- Final **Sign** is all-or-nothing for the batch: revalidate every permission,
  selection, and limit first, then create all job rows in one database
  transaction and enqueue them. If any job fails validation, none are queued
  and the prepared inputs remain for correction or cancellation.

### Upload lifecycle

- Uploads and inspections are prepared before the final Sign action.
- Cancelling or closing the modal deletes every prepared but uncommitted input
  artifact.
- Prepared uploads have no job row yet, so the existing job-referenced input
  sweep cannot see them. Add `CleanupAbandonedInputsAsync` to artifact storage,
  mirroring the abandoned-output sweep: delete input files older than 24 hours
  that no `signing_jobs.InputArtifactReference` references. Twenty-four hours
  exceeds any realistic wizard session.
- No job is visible or queued until the final Sign action.

## Selected-entry UX semantics

- The UI never lets the user select an already-signed file.
- The API can still submit a signed exact path; the worker fails the job.
- Extension mode is the only mode that silently preserves signed candidates,
  and the UI explains that behavior.
- The API documentation states that extension mode may sign unsigned
  third-party files that happen to match; exact mode and the UI picker are the
  way to avoid that.

## Implementation slices

1. **Domain and persistence**
   - `NupkgInnerEntries` on `SigningJob`, mutual exclusion, immutable after
     enqueue.
   - EF configuration, migration, snapshot.
   - API parsing, validation, exact-entry echo in the status response.
2. **Preflight and worker**
   - Preflight selects unsigned entries and returns preserved entries.
   - Exact mode strict signature check.
   - New `NUPKG_INNER_NONE_UNSIGNED` code.
   - Processor signs only selected entries; audit records signed and preserved
     counts.
   - Stale recovery condition includes exact entries.
3. **UI and prepared-upload cleanup**
   - Package inspection service returning entry path, type, size, and
     `Signable`/`AlreadySigned`/`InvalidPe`/`TooLarge` status.
   - Two-step wizard for packages; single-step fallback for other artifacts.
   - Prepare/commit split, back invalidation, all-or-nothing batch commit,
     cancellation cleanup, mixed and multi-package queue.
   - `CleanupAbandonedInputsAsync` plus retention wiring.
   - Job details and status display exact entries.
4. **Documentation and verification**
   - API, security model, testing, operator UI docs.
   - Unit, integration, bUnit, and repack byte-preservation tests.

## Test matrix

- Extension mode: signed dependency preserved; unsigned own DLL signed; its
  bytes are unchanged; package signature verifies.
- Extension mode: all candidates signed → `NUPKG_INNER_NONE_UNSIGNED`, no key
  access, no download.
- Extension mode: no `.exe`/`.dll` candidates → `NUPKG_INNER_NONE_FOUND`.
- Extension mode: more than 64 candidates → `NUPKG_INNER_LIMIT_EXCEEDED`
  before key access.
- Exact mode: only selected unsigned entries are signed; every unselected
  entry hash is unchanged across rebuild.
- Exact mode: selected signed entry → `NUPKG_INNER_ALREADY_SIGNED` before key
  access.
- Exact mode: missing, case-mismatched, directory, unsafe, duplicate, and
  unsupported paths fail closed.
- API: both selectors → 400; entries on non-nupkg → 400; exact entries echoed
  in status; package-only unchanged.
- Limits: upload policy evaluation and worker evaluation use the same exact
  selection.
- UI: non-nupkg has no stepper; nupkg has two steps; signed, invalid-PE, and
  oversized rows disabled; signable rows default checked; select-all; none →
  package-only; more than 64 candidates blocks inner selection; cancel removes
  prepared inputs; back invalidation on permission/queue change; mixed and
  multi-package queues.
- Batch: one invalid prepared job queues none; no partial batch.
- Retention: unreferenced prepared inputs older than 24 hours are deleted;
  job-referenced inputs are not.
- Stale recovery removes workspaces for exact-selector jobs.

## Open decisions intentionally left to the builder

- Whether the package inspection list is rendered as a table or a list, as
  long as the accessibility and disabled-state contract holds.
- The exact internal type used to hold prepared uploads and per-package
  selections.
- Whether the two-step UI uses one reusable dialog component or keeps the
  stepper inline in `Jobs.razor`.
