# Tokens UI contract

## Purpose

Tokens manages physical token registration and complete X.509 inventory. It does not select a default signing certificate. [Signing Permissions](signing-permissions.md) determines which certificate a user/API Client may use.

## List and modals

- Add Token is at the right of the page header. V1 displays a single physical registration, so no artificial list filter is provided; discovery appears inside the Add Token modal.
- Add Token opens the enrollment wizard as a modal. V1 supports one enabled physical registration; a second registration cannot be opened while a token is active.
- Details at the row end opens the details modal. Runtime mutations and PIN forms are not embedded in the list row.
- Long modals scroll; certificate thumbprints/module paths remain readable without overflow. Alerts and nested groups use consistent padding/gaps.

## Enrollment flow

1. PIN-free discovery shows identities from the Worker's configured modules. Selection binds module + slot + serial + manufacturer, with no first-token fallback.
2. The user verifies the physical identity. A token requiring a PIN or not yet exposing certificates must be able to reach the encrypted-PIN step; discovery output is not a complete authenticated inventory.
3. Browser WebCrypto encrypts the PIN before Worker provisioning. Plaintext never reaches the Web backend, PostgreSQL, or ENV. PIN persistence is exclusively a UI + PostgreSQL setting; key material remains Worker-only.
4. Enrollment obtains a fresh authenticated Worker inventory, reading public and PIN-protected certificates with complete DER/CKA_ID. Incomplete/malformed inventory or changed identity stops enrollment; errors never produce silent partial registration.
5. Inventory is persisted. Ineligible, expired, or keyless certificates create no signing authority. Permission activation requires private-key proof and fresh MFA.

PIN/native session failures follow zeroization/soft-lock recovery; polling never automatically retries a wrong PIN. Plaintext PIN is not passed as a process argument.

## Details

The details modal displays physical registration identity, slot/module, complete certificate inventory, encrypted-PIN state, and key-failure state **only for that registration**. A retired token's soft-lock does not apply to another physical registration.

Token retirement does not transfer certificates/permissions to another physical token. Permissions targeting a retired registration fail closed at runtime. Historical audit/jobs remain; re-enrollment creates a new persistent identity.

## Migration

The Tokens page has one **Migrate** action. It opens an explicit wizard with two paths:

- **Move to a new token.** The current registration is shown first as the source even when it is not attached. Other discovered tokens are listed below; exactly one target is selected. The new token PIN and operational settings are entered, then the certificate mapping is reviewed, then the source is retired and the target is activated.
- **Update certificates on the current token.** The current token must be attached. Known and found certificates are compared; new certificates are added without permissions, missing certificates are retired, and permissions are moved only through explicit mapping.

Certificate identity is the SHA-256 DER fingerprint. Labels are display-only. Every old certificate referenced by a permission is shown, including disabled permissions, so the operator can move it now instead of doing manual cleanup later. A target is required for every certificate with enabled permissions; disabled-only mappings are optional. A target must pass code-signing eligibility and live private-key verification against the target token. Duplicate principal/certificate results abort the operation.

No database change occurs before the final confirmation. The commit re-reads the registration, re-scans the token, and compares the preview snapshot; a changed token or permission set aborts the operation. New-token replacement retires the old registration and certificates, activates the new registration and certificates, and repoints mapped permissions in one PostgreSQL transaction. Permission IDs are preserved and revisions are bumped, so in-flight jobs bound to the old revision fail closed and must be resubmitted. The old registration is a soft-delete; audit and certificate history remain.

PIN transition is staged: the new PIN is validated and prepared, the database transaction commits, then the prepared PIN is activated. If activation fails, the new token is active but blocked and the PIN can be re-entered. The Add Token flow is unchanged and remains the only path for first enrollment.

## Security acceptance

- Browser-visible controls alone do not enforce fresh-MFA mutations; services and Worker boundaries also verify authorization/identity.
- There is no free-text signing thumbprint input. Certificates are selected from enrolled inventory when creating a permission.
- Wizard cancellation clears the temporary PIN input without silently changing persisted configuration or another token's permissions.
- V1 supports one token, many certificates, and many permissions. V2 preparation is the collection/persistent-identity model, not an ENV/global singleton certificate fallback.

The [upgrade instructions](signing-permissions-upgrade.md) and [physical E2E procedure](../operator/physical-token-smoke-test.md) apply. Automated visual inspection is not human approval; do not report hardware E2E completion without a physical SafeNet test.
