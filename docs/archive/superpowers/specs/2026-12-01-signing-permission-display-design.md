# Signing Permission Display

Status: Approved for implementation. Base: `18c10e959ea00a4553ba61ba895d6d7d2b3f99bc`.

## Goal

Make signing permissions easy to identify without repeating long generated names, principal metadata, certificate labels, and thumbprints.

## Current behavior

- The admin page generates `SigningAssignment.Name` from the principal label and certificate label. User labels can include usernames; API client labels can include owner details.
- The admin table then repeats principal, type, and thumbprint. User/client detail tables repeat generated `Name` beside certificate label. The job permission selector repeats `Name`, certificate label, and thumbprint.
- `Name` is required and stored with a 255-character limit, but is not unique and does not authorize signing. The API permission-list response also returns `Name`.

## Approaches

1. **Selected: presentation-only cleanup.** Render the principal and certificate relationships directly. Keep the stored and API `Name` values unchanged. This removes duplicate UI text without changing the API or database.
2. **Rewrite and backfill stored names.** Shorten generated values and migrate existing rows. Rejected for this UI issue: it changes existing API response values, needs migration approval, and leaves the principal/certificate duplication in the UI.
3. **Visually truncate the current name.** Rejected: truncation hides which principal or certificate was selected and does not remove repeated fields.

## Decisions

- In the admin list, show principal name as primary text and `User`/`API client` plus assignment ID as muted secondary text.
- Show certificate label as primary text and the full thumbprint as muted monospace secondary text. Use both: labels are readable but may repeat; thumbprints distinguish certificates.
- Remove generated `Name` from visible rows in the admin list, user details, API client details, and the `/jobs` permission selector. Keep the selector explicit and unselected by default.
- Preserve permission enabled state, actions, principal/certificate filters, and search. Search should include stored name, principal, certificate label, and thumbprint.
- Keep stored `SigningAssignment.Name`, name generation, API response shape, and database schema unchanged. No migration, backfill, or direct database access.

## Constraints and non-goals

- Authorization continues to use explicit assignment ID, principal, certificate, and current enabled/revision checks. Names remain display metadata only.
- Do not add editable permission names, new aliases, or a database migration.
- Keep repository UI text in English.

## Acceptance

- The admin list and user/client detail tables show principal and certificate identity without displaying the redundant generated name.
- Certificate label and full thumbprint remain visible, with the thumbprint visually secondary.
- The `/jobs` selector shows certificate label and thumbprint, preserves explicit selection, and does not preselect a permission.
- Existing stored/API name values remain untouched; no schema or data changes occur.
- Focused UI contract expectations are updated and the Web build succeeds.
