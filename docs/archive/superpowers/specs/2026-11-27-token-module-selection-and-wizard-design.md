# Token Module Selection and Add-Token Wizard Polish

## Intent

Let admins control every PKCS#11 module, including the bundled OpenSC, and make the add-token wizard honest about certificate-less tokens and visually consistent with the initial setup and health surfaces.

## Problems

- The scanner always appends the bundled OpenSC module, so an admin cannot disable OpenSC even when it reports a different serial and no certificates for the same physical token.
- The runtime setting is called "Additional PKCS#11 modules", but candidates are only discovered in the vendor mount; OpenSC is not selectable.
- The wizard lets an admin select a token with zero certificates, then the flow only fails later.
- The wizard stepper does not match the minimal initial-setup stepper.
- The selected-token panel uses read-only text fields and a verbose table; "Token label" casing and layout diverge from the health card.

## Goals

- Add a runtime boolean `pkcs11.include_opensc` (default `true`) that controls whether the bundled OpenSC module is scanned.
- Show one module list containing the bundled OpenSC entry and every vendor-mount candidate; unchecking everything loads no module.
- Keep existing installations behavior-identical: absent key or `true` keeps OpenSC; no data migration.
- Warn when discovery sees no certificates; enrollment still proceeds to the PIN step because PIN-protected certificates are only readable with an authenticated inventory, and the server remains the fail-closed point.
- Remove the default-certificate explanatory sentence.
- Use the initial-setup stepper presentation for the add-token wizard.
- Restyle the selected-token panel like the health card; certificates show count plus compact label/thumbprint rows.
- Remove `Preparing...`; the first-scan alert carries a loading indicator, and `Listening...` appears only after the first scan.

## Non-goals

- No change to signing, enrollment inventory validation, or certificate selection.
- No automatic retry or discovery outside the OpenSC default paths and `/usr/lib/pkcs11`.
- No migration of stored `pkcs11.modules` values.
- No redesign of the token table or details dialog beyond the status cell for certificate-less tokens.

## Approaches

- **Selected — new include flag:** `pkcs11.include_opensc` keeps empty `pkcs11.modules` backward compatible while making disabling everything possible. Cost: one key through snapshot, worker, and UI.
- **Authoritative module list with migration:** Simpler state, but requires architecture-specific seeding and silently stops scanning for installations with an empty stored value. Rejected.
- **Keep OpenSC mandatory:** Rejected; it blocks the reported vendor-token conflict.

## Design

### Module catalog and selection

- `Pkcs11ModuleCatalog` returns existing bundled OpenSC default paths plus top-level `*.so` entries in `/usr/lib/pkcs11`, de-duplicated and sorted.
- `Pkcs11ModuleCandidatesResponse` gains `BundledPaths` so the Web UI can bind those rows to the include flag while keeping them in the same list.
- Add `pkcs11.include_opensc` to `RuntimeConfigurationDefaults` (boolean, default `true`), the snapshot record, both snapshot readers, and the settings save payload.
- Rename the `pkcs11.modules` definition to "PKCS#11 modules" with a description that no longer says "additional".
- Worker `ResolveModulePathsAsync` reads the flag; modules = explicit paths + enabled registered token modules, plus the bundled OpenSC path only when the flag is true. Empty selection yields zero modules.
- PC/SC reachability probing no longer depends on an OpenSC inventory entry; it probes whenever at least one module path is scanned.

### Settings UI

- The module list renders bundled paths first with a `(bundled)` suffix, bound to `_includeOpenSc`; other candidates bind to `pkcs11.modules`.
- Filtering, raw-list escape hatch, and refresh behavior stay as they are. The raw list edits explicit modules only.
- Dirty and save paths include the new flag.

### Add-token wizard

- Selection stays available for `Operable` and `PinRequired` tokens; discovery certificates are not authoritative because PIN-protected objects appear only during the authenticated enrollment inventory.
- A selected token with zero detected certificates shows a warning in the selection panel.
- Saving a token whose authenticated inventory has no readable certificates fails closed; that specific server error renders as a warning.
- Remove the "No default certificate is selected..." sentence.
- Selected-token panel: `Token Label` and `Serial number` render as caption plus body text like the health card. Certificates render as a count and a compact list of label plus wrapping monospace SHA-1 thumbprint; no table header.
- Stepper uses `setup-stepper-nav` / `setup-stepper`; remove the wizard-specific stepper CSS.
- Scan status shows nothing before the first scan; the "Waiting for the first token scan" alert gains a spinner on its right. After the first scan the status shows the green dot and `Listening...` with no timestamp and no error variant; errors stay in the alert.

## Verification and delivery

- Catalog test covers bundled plus vendor candidates.
- Scanner tests cover flag true/false and empty explicit selection.
- Runtime configuration tests cover the new key default, normalization, and snapshot.
- Settings UI tests cover bundled checkbox, disabling it, and save payload.
- Tokens UI tests cover certificate-less selection blocking, removed sentence, stepper class, health-style fields, certificate count/list, spinner alert, and absence of `Preparing...`.
- Run focused UI and worker tests, then a Web Release build. Commit and push with `[skip ci]`; deploy to the VM only after the build and tests pass.
