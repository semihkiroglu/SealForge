# V1 certificate inventory and signing permissions — design contract

Status: **work in progress on `feat/token-certificate-permissions`**. This document is a
contract for the staged implementation, not a claim that authorization is already enforced.
The production `main` behavior must remain unchanged until the complete contract is tested.

## Decisions

1. **Token registration is not certificate selection.** The V1 Add Token wizard
   enrolls one PKCS#11 token (module, slot, label, serial) with its entire
   readable X.509 certificate inventory. No default signing certificate is
   stored. The first certificate returned by PKCS#11 has no privileged status.
2. **Detection is not eligibility.** A readable certificate is a *candidate*,
   not proof of a corresponding usable private key or code-signing EKU.
   Certificate eligibility and a matching private key must be checked before
   a permission can be activated/used. Do not ask for or cache the token PIN in
   certificate inventory or signing permissions.
3. **Signing Permissions authorizes a principal to use one certificate.**
   Each active permission binds exactly one existing enabled user **or**
   API client to one enrolled certificate. Multiple principals may receive
   permissions for the same certificate. V1's single-token limit does **not**
   limit the number of permissions.
4. **No implicit selection.** If a principal has multiple allowed certificates,
   the interactive Sign page requires choosing a permission. The API client
   must specify an explicit `assignmentId` in job submission. A missing,
   disabled, unauthorized, stale or ambiguous choice is rejected. Do not use
   the first match or fall back to a worker startup thumbprint.
5. **Deny by default.** An authenticated user or an API key with the `submit`
   scope does not automatically gain certificate-use rights. Administrators
   require an explicit permission for signing too; the initial admin can
   grant permissions using the separately MFA-protected admin management path.
6. **Pin the intended certificate to the job.** Persist the immutable
   permission ID, principal ID, registered token identity and full certificate
   fingerprint on each job. Authorization is checked before enqueue and
   again before the worker touches a private key. Revoke/disable after enqueue
   must prevent a pending job from signing. The worker must verify that the
   matched token/key/certificate is exactly the authorized target.
7. **Protect API job ownership.** Persist `ApiClientId` on API-submitted jobs.
   API status/download require both the appropriate scope *and* matching
   ownership, not knowledge of the job UUID alone. Interactive jobs stay
   associated with their user.
8. **Token replacement cannot transfer permissions.** A newly enrolled token
   or certificate, even with a similar label, does not inherit old
   certificate permissions. Token identity must be stable and must not rely
   solely on a slot number. On token removal, existing permissions remain
   auditable but unusable. Re-enrollment requires explicit admin review.
9. **V2-ready modeling.** Prefer a stable registered-token ID plus
   token-certificate ID with a unique certificate identity under each token.
   Do not model permissions as global `token.selected_thumbprint` values.
   The V1 cardinality limit applies to operational tokens only, not to
   certificates or permission rows.
10. **Compatibility is explicit, never silent.** Existing single-certificate
    configuration must be migrated and reviewed, not automatically treated as
    blanket authorization. Environment overrides cannot change the certificate
    chosen for an already-authorized job. Reject mismatches rather than
    silently signing with a different certificate.

## Planned implementation sequence

- [x] Capture and show the token certificate inventory without choosing a default
      (initial scaffold; does not yet enforce signing permissions).
- [ ] Stable registered-token/certificate persistence and code-signing eligibility
      checks (EKU, time validity, association with token private key).
- [ ] Signing Permissions CRUD UX: User/API Client radio selection, certificate
      dropdown sourced from eligible enrolled certificates, mandatory choice,
      clear grant/revoke state, duplicate and principal-state validation.
- [ ] Single authorization decision service shared by interactive and API
      submissions, default deny, MFA-protected administration.
- [ ] Job target/ownership schema migration, endpoint changes and explicit
      permission selector in the Sign UI and multipart API.
- [ ] Worker-side reauthorization and per-job PKCS#11 certificate binding.
      No singleton certificate thumbprint, no alias fallback.
- [ ] Integration tests: multiple certs in one token, two users for same cert,
      cross-client status/download isolation, stale queue revocation, hotplug,
      token replacement, legacy configuration migration and negative cases.
- [ ] Update operator/installer documentation, then build and run the physical
      SafeNet token end-to-end test before proposing merge to `main`.

## Interim branch behavior

At the initial scaffold stage a newly registered token does not configure the
legacy worker thumbprint. Signing therefore remains **fail-closed** until
per-job permissions are implemented. Do **not** deploy this intermediate
branch to a signing environment expecting functional signing. The legacy
`TokenSelection.CertificateThumbprint` field remains readable solely for
migration; no new enrollment writes an implicit certificate choice.
