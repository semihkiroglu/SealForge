# Settings: Per-Tab Reset and Module Checklist

## Intent

Make the Signing settings understandable: replace the free-text PKCS#11 module list with a filterable checklist of discovered modules, and replace the misleading global "Reset other settings to recommended" button with a per-section reset whose scope matches its label.

## Problem

The current button resets 10 of 12 runtime settings and deliberately skips `signing.timestamp_url` and `pkcs11.modules`, so "other settings" is accurate but opaque. A true global reset would clear the timestamp authority URL, whose recommended value is empty, and signing is fail-closed while it is empty. The Signing tab also asks admins to type absolute `.so` paths while a candidate list already exists next to the field.

## Goals

- Each settings section except Signing gets one reset button labeled `Reset to recommended`.
- Reset changes only the active section's form fields; it does not persist. The global `Save changes` button still applies everything.
- Signing shows no reset button.
- Signing lists discovered modules as checkboxes with a case-insensitive path filter.
- Selected module paths that are not currently discovered stay visible and checked, marked as not found, so saving never drops them silently.
- Keep a collapsed raw-list editor as an escape hatch for paths outside `/usr/lib/pkcs11` and for candidate discovery failures.
- Keep the existing link to Admin → Tokens.

## Non-goals

- No change to the Worker candidate endpoint, DTO, validation, or `pkcs11.modules` storage format.
- No immediate persistence on reset, no new confirmation dialog, no new runtime settings.
- No redesign of other settings sections beyond the reset button.

## Approaches

- **Selected — per-section reset:** Scope matches the label, TSA URL cannot be wiped by accident, and no new dialog or persistence path is needed. Cost: reset markup is repeated for three sections.
- **Global reset with confirmation:** Truly resets all 12 settings, but one click plus confirm blocks signing until the TSA URL is re-entered. Rejected.
- **Rename only:** Leaves a global button that resets "other" settings under an all-settings label. Rejected as misleading.

## Design

Layout:

- The timestamp authority URL field spans the full content width; it no longer shares a row with the module list.

Reset:

- Render the reset button in the existing bottom action bar only when `_activeSection != 2` (Signing).
- Reset dispatches by active section:
  - Artifact Retention: debug retention, never-downloaded TTL, post-download TTL, failed-input TTL, per-job post-download expiry, sweep interval.
  - Token PIN: PIN persistence.
  - Authentication & MFA: session idle timeout, session absolute lifetime, MFA freshness window.
- Per-field reset buttons already present on numeric fields stay unchanged.

Module checklist:

- Replace the always-visible module textarea with:
  - Filter field labeled `Filter modules` bound to a new `_moduleFilter` string.
  - Checklist rows built from union of discovered candidates and currently selected paths, preserving candidate order and appending selected-but-undiscovered paths.
  - Each row is a checkbox bound to selection state; toggling adds or removes the path from `_pkcs11Modules`. Selected-but-undiscovered rows show `— not found under /usr/lib/pkcs11`.
  - Empty filtered result message: `No modules match the filter.`
- A text button `Advanced: edit raw list` toggles the raw textarea bound to the same `_pkcs11Modules` string. No duplicate state.
- Existing loading, error, empty-discovery, refresh, caption, and Tokens link behavior is preserved.

## Verification and delivery

Update `tests/SealForge.Tests/AdminSettingsUiContractTests.cs`:

- Signing persists a selection made by checkbox and by the advanced raw list.
- Checkbox toggles on and off; filter narrows rows; selected-but-undiscovered path renders checked with the not-found marker.
- Reset on Artifact Retention and Authentication & MFA changes only that section's fields; Signing renders no reset button.

Run the focused UI contract tests and a Web build. Commit and push only task-scoped files. Deploy only after separate approval.
