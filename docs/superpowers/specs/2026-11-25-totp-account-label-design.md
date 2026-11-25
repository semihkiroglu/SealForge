# TOTP Account Label Design

## Intent

Make authenticator entries identify the exact SealForge account consistently during initial setup and MFA re-enrollment.

## Goals and non-goals

- Use `Username@RealmName` as the TOTP account label, yielding `SealForge: Username@RealmName` in authenticators that display the issuer prefix.
- Generate the account label, `otpauth` URI, and QR image through one shared implementation.
- Preserve issuer `SealForge`, secret generation, SHA1, six digits, and 30-second period.
- Do not change login identity, MFA verification, stored secrets, or existing authenticator entries.

## Approaches

- **Shared QR generator (selected):** One helper formats the account label and creates the URI and QR image. Setup supplies the entered username and built-in realm name. Re-enrollment resolves username and realm name from the authenticated user's selected realm identity.
- **Share only the URI or issuer:** Callers still compose account labels independently, leaving the inconsistency possible.
- **Keep per-page generation:** Smallest immediate diff, but preserves duplicated behavior and future drift.

The shared generator is the smallest approach that enforces one label contract.

## Constraints and decisions

- Use `AuthRealm.Name`, not its editable display name, for stable `RealmName`.
- Re-enrollment must use the authenticated session's realm ID to select the matching username; users may have identities in multiple realms.
- If the matching identity cannot be resolved, do not substitute the display name, because that would violate the label contract.
- Keep repository code and tests in English.

## Validation

- Test the shared helper's exact account label and URI parameters.
- Verify both setup paths call the shared QR generator.
- Run focused TOTP/UI tests and the Web build.
