# Token Details Modal Cleanup

Status: approved.

## Intent

Reduce redundant Token Details copy and make certificate and key-access details easier to scan. Route token status badges to their relevant tabs and isolate re-enable review in a dismissible modal.

## Approaches

1. **Keep the Certificates tab and remove its explanation.** Smallest diff, but leaves inventory split from token details.
2. **Move a compact certificate list into General and remove the tab.** Recommended: matches the requested layout and Add Token’s label/thumbprint presentation.
3. **Keep Security’s explanation and plain status text.** No layout change, but keeps redundant MFA guidance and an unbadged count.
4. **Use a single-line Security header with a status badge.** Recommended: keep “Key access,” show `1 locked` in a colored badge, and remove the explanatory paragraph.
5. **Keep long Key Instance text.** No layout change; wastes table width.
6. **Truncate Key Instance visually and retain the full ID in its title.** Recommended: compact table while preserving the diagnostic identifier.
7. **Keep re-enable review inline.** Smaller change, but leaves review mixed into the Security tab.
8. **Open a dismissible re-enable modal from Review.** Recommended: separates the confirmation flow and allows closing without mutation.
9. **Keep the standalone Review action in the token list.** Direct action, but adds a weak-looking link beside the status badge.
10. **Remove that action and make every Key access badge open Security.** Recommended: one consistent badge target for all statuses, without adding another link.
11. **Keep PIN badges passive.** Simple, but leaves the Signing details one click farther away.
12. **Make each status badge open its relevant tab.** Recommended: PIN opens Signing; Key access opens Security.

## Design

- Keep the General status alert and identity fields. Remove the duplicate Certificates count field.
- Show certificate count, labels, and SHA-1 thumbprints below identity fields. Show a concise empty state when inventory is empty.
- Remove the Certificates tab. Move Security tab selection and message indices from `3` to `2`.
- In Security, show “Key access” and the existing summary in one row, with the summary inside a color-coded badge. Remove the explanatory paragraph; do not change MFA or key-access behavior.
- Show the registered token label instead of the generic key-access display name. Use the same label in the “Re-enable Token” title.
- Remove `State` and `Can Sign`: `CanSign` is `!IsLocked`, while displayed state is derived from `IsLocked`.
- Truncate Key Instance visually; retain the full ID as a title. Remove stale-MFA explanatory copy from the re-enable card; preserve the MFA flow and authentication-required state.
- `Review` opens a secondary re-enable modal over Token Details. Use the token label in its title. Provide close and Cancel actions that clear the selection and confirmation phrase without re-enabling the key. Disable dismissal while a token action is running.
- Remove the standalone `Review` button from the token list. Make the PIN badge an accessible click target for Token Details → Signing, and every Key access badge an accessible click target for Token Details → Security. Keep the existing Details action; add no new link.
- Keep the existing fresh-MFA modal above the review modal. Cancelling MFA returns to the still-open review modal.
- Reuse Add Token’s certificate-row styling. Preserve certificate data and signing-permission behavior.
- Update affected UI contract tests. Do not run tests or builds under the current task instruction.

## Scope

Only Token Details and token-list markup, shared certificate-list and key-instance styling, related tab-index handling, re-enable modal state, and affected UI test expectations change. No certificate discovery/selection or MFA/key-access behavior changes.
