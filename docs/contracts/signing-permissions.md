# Certificate inventory and Signing Permissions

This is the current contract on `main`.

## Inventory

Token enrollment is not certificate selection. `registered_tokens` stores module, slot, serial/manufacturer, and persistent physical registration ID. `token_certificates` stores complete X.509 DER, SHA-1 thumbprint, full-DER SHA-256 fingerprint, and PKCS#11 CKA_ID. Web re-scans through the Worker during enrollment; malformed, unreadable, or ambiguous inventory is not silently recorded as complete. Ineligible certificates remain in inventory but cannot be authorized. There is no first/default certificate.

Eligibility checks cover DER, explicit code-signing EKU, digital-signature key usage when present, validity, non-CA status, and RSA of at least 2048 bits or a supported ECDSA curve. Private-key matching requires both CKA_ID and verification of a random challenge signature with the certificate's public key.

## Permissions and job targets

- UI: **Signing Permissions**, `/admin/signing-permissions`. A permission binds one user **or** API Client to one enrolled certificate. Selection is from the dropdown, not manual thumbprint entry. Multiple principals may be authorized for the same certificate; duplicate principal/certificate pairs are rejected.
- API Clients are machine principals, not dependent identities of a user. Each client records an accountable owner (an enabled user at assignment time) for lifecycle/audit purposes: ownership grants no API scope or signing authority and no artifact download; it grants read and cancel visibility over that client's signing jobs on the personal Jobs page. Disabling the owner neither disables the client nor revokes its permissions. Signing authority still requires an explicit permission.
- Client Details lists only permissions bound to that client. User Details lists only permissions bound directly to that user; permissions held by API clients the user owns remain separate and appear in each client's details. Ownership never inherits signing authority.
- Deleting a client is a soft delete: its key is revoked, access stops immediately, and it disappears from administration lists, while audit, signing permission and job history remain resolvable. Scopes, expiry and IP allowlist are editable on the existing key and enforce the same fail-closed validation as creation.
- Activation requires a fresh-MFA admin session, active principal, eligible certificate, and the Worker's live private-key verification. Existing permissions can still be revoked when PIN/token access is unavailable.
- Admin role and API `submit` scope alone do not grant signing authority. Web requires explicit permission selection even with one option. API multipart requests require one explicit **`assignmentId`**, the permission ID. `GET /api/v1/signing-permissions` requires `submit` and lists only the API Client's own enabled, authorized permissions, never another principal's.
- Jobs store immutable principal, permission ID/revision, token/certificate IDs, and SHA-1/SHA-256 identity. Authorization is rechecked after upload and before Worker private-key access; permission changes during scan/key preflight are also checked before signing.
- Queued revocation, principal disablement/expiry, token retirement, or permission changes reject the job. Revoke/regrant does not restore authority to an old job. API status/download is restricted to the owning API Client; foreign IDs return 404. Interactive user ownership is preserved separately.
- Native preflight verifies exact slot/serial/manufacturer, full DER hash, CKA_ID, unique alias, and cryptographic key match. There is no ENV, prebuilt-config, subject, or first-slot/certificate fallback. Success evidence must match the job target. Timestamping and verification are mandatory; an empty timestamp URL on the active token blocks signing, with no timestamp bypass/disable path.

## Configuration and security

UI + PostgreSQL is the only source of UI-managed runtime settings. Token/slot/module registration is relational. Additional discovery modules `pkcs11.modules` and other Settings fields use canonical runtime records; the TSA URL and PIN persistence are token-owned fields on the active registration. ENV overrides none of them. OpenSC is bundled for discovery, not automatic signing selection. The vendor `.so` read-only mount is a deployment requirement; selecting the module is a UI operation.

Infrastructure/bootstrap values such as DB connections, internal authentication, and secret/lease paths remain in ENV/files where needed. PIN handling is browser WebCrypto → encrypted envelope → short-lived Worker lease; plaintext never moves into DB/runtime configuration. PIN zeroization, token-scoped soft-lock, fresh-MFA re-enable, and audit remain enforced.

V1 supports one **enabled physical token**, multiple certificates, and multiple permissions. The one-token limit is enforced by the enabled-registration unique index in `registered_tokens`, not by permission count. Persistent token/certificate/job identities prepare the data model for V2 multi-token support; multiple Workers/topologies are outside this work. Token removal retires its registration rather than deleting audit/certificate/permission history. Re-enrollment receives a new ID and inherits no old permissions; token or certificate migration copies authority only through an explicit operator mapping by SHA-256 DER fingerprint, never by label.

## Compatibility and acceptance

There is no backward compatibility. Old global selection/runtime aliases are not read or automatically converted to authority. A database with old signing assignments cannot satisfy the new required columns, so PostgreSQL aborts the migration and the transaction rolls back unchanged. Follow the [safe upgrade and archive/reset procedure](signing-permissions-upgrade.md); silent data loss and destructive downgrade are not allowed.

Unit, integration, security/regression, and real SoftHSM/Jsign tests do not replace physical SafeNet verification. Report build/test results and physical test status separately. Commits use `[skip ci]` when instructed; never claim CI success when no run was triggered.
