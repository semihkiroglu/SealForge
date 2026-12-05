# Tokens UI contract

## Purpose

Tokens manages physical token registration and complete X.509 inventory. It does not select a default signing certificate. [Signing Permissions](signing-permissions-design.md) determines which certificate a user/API Client may use.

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

## Certificate inventory refresh

The details view offers **Refresh certificate inventory**. The service re-reads the authenticated inventory for the same physical identity (module, slot, serial and manufacturer). Existing certificate fingerprints keep their IDs and permissions; new fingerprints are added without implicit authority; missing fingerprints are retired, not deleted. Permissions targeting a retired certificate fail closed. A reappearing fingerprint is reactivated with its original durable ID.

This is the certificate-renewal path for a token that is still present. A different physical token still follows the removal/re-enrollment path.

## Permission migration after token replacement

After a token replacement, **Migrate permissions** can map permissions from the most recently retired registration to the current one. The mapping is exact and unique by certificate label; ambiguous labels abort the whole operation. Permission IDs are preserved and their revisions are bumped, so API clients keep their `assignmentId`. A missing or ambiguous certificate label aborts the whole migration. Before any row changes, every mapped new certificate must pass live private-key validation through the Worker; missing PIN or a failed challenge also aborts the whole migration. In-flight jobs bound to the old revision fail closed and must be resubmitted. No permission authority is inherited silently; permissions on retired certificates already fail closed.

## Security acceptance

- Browser-visible controls alone do not enforce fresh-MFA mutations; services and Worker boundaries also verify authorization/identity.
- There is no free-text signing thumbprint input. Certificates are selected from enrolled inventory when creating a permission.
- Wizard cancellation clears the temporary PIN input without silently changing persisted configuration or another token's permissions.
- V1 supports one token, many certificates, and many permissions. V2 preparation is the collection/persistent-identity model, not an ENV/global singleton certificate fallback.

The [upgrade instructions](signing-permissions-upgrade.md) and [physical E2E procedure](physical-token-smoke-test.md) apply. Automated visual inspection is not human approval; do not report hardware E2E completion without a physical SafeNet test.
