# API Docs Hero Brand Mark

## Intent

Replace the generic API glyph in the right side of the authenticated API Docs hero with a restrained SealForge brand mark.

## Goals

- Reuse the existing `symbol-on-light.svg` and `symbol-on-dark.svg` assets in `src/SealForge.Web/wwwroot/brand/`. Their hashes match the corresponding assets in `sealforge-brand-kit.zip`.
- Keep the current hero tile, placement, size, and mobile behavior.
- Choose the mark variant that contrasts with the current light or dark theme.
- Treat the mark as decorative so it adds no redundant accessible name.
- Keep the change scoped to API Docs.

## Non-goals

- Rebrand other application surfaces or change the site identity.
- Copy another asset, add a dependency, or alter API documentation content.
- Deploy the change.

## Approaches

- **Selected — seal symbol in existing tile:** Fits the compact right-side area, preserves layout, and avoids repeating the SealForge name already in the hero heading.
- **Full horizontal logo:** Rejected because it is wider and repeats the product name.
- **New illustration or pattern:** Rejected because it adds artwork beyond the requested logo.

## Design

Replace the hero's API glyph with the SealForge seal symbol. Use the light-mark SVG against the existing dark primary tile in light mode, and the dark-mark SVG against the light primary tile in dark mode. Preserve the current tile rotation and hide it at the existing mobile breakpoint. Mark both image variants decorative with empty alternative text.

## Verification and delivery

Add a focused API Docs UI contract assertion for the brand mark and decorative semantics. Run the focused UI test and Web build. Commit and push only task-scoped files to `main`; preserve existing unrelated work. Do not deploy until the user separately approves deployment.
