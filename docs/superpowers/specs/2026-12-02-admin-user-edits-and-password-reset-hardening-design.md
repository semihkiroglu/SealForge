# Admin User Edits and Password Reset Hardening

## Intent

Give administrators a complete local-user management surface without turning the
administrator into the password holder. Administrators can change a user's
display name and local username, while password management stays on the
existing reset-code model: the administrator issues a one-time code and the user
chooses the password.

The same change closes the reset-code findings from the 2026-12-02 review:
authorization and rate limiting live at the service boundary, code issuance and
audit are atomic, codes are single-use under concurrency, older codes are
revoked on replacement, and consumption no longer scans every active code.

## Goals

- Edit `User.DisplayName` for local and LDAP-backed users.
- Edit the local `UserIdentity.Username` for users that have a local identity.
  LDAP usernames remain directory-owned and read-only.
- Keep LDAP passwords directory-owned. Never add a local password to an LDAP
  identity.
- Enforce fresh-MFA administrator authorization inside the service that issues
  reset codes, not only in the Blazor component.
- Enforce password-reset generation and consumption rate limits inside the
  service, including durable block persistence.
- Store only a reset-code hash. Add a non-secret SHA-256 lookup hash so
  consumption can find one row without PBKDF2-verifying every active code.
- Make code issuance, previous-code revocation, and audit one transaction.
- Make consumption, password replacement, security-stamp rotation, single-use
  marking, and audit one transaction. A concurrent second consumption fails.
- Audit generation denials, consumption failures, and consumption successes.
- Keep the existing reset-code model. Do not add an administrator-set password
  or an initial-password reset path.

## Non-goals

- No email, SMS, or self-service forgotten-password flow.
- No direct administrator password entry for another user.
- No LDAP password reset, LDAP username edit, or LDAP bind-secret change.
- No MFA behavior change. Password reset continues to preserve MFA and recovery
  codes; `recover-admin` continues to force MFA re-enrollment.
- No Visual Studio/VM deployment. Source, tests, and documentation only.

## Current Behavior

`Admin/Users` can create a user, enable/disable, grant/revoke admin, reset MFA,
generate a reset code, and delete. Display name and username are shown as
read-only fields. `AdminPasswordResetService` issues a 256-bit code, stores an
ASP.NET Core `PasswordHasher` hash, and exposes the plaintext once. The user
consumes it at `/password-reset` and chooses a new password.

Generation and consumption rate limiting currently live in the Razor pages.
The service does not validate the admin session, does not use the supplied
client IP, scans all active codes with PBKDF2, does not atomically claim a code,
and writes the code before its audit record. These are the findings this design
closes.

## Approaches Considered

### User edits

1. **One atomic edit dialog and service method (selected).** Display name and
   optional local username are saved together. One audit transaction, one
   unique-constraint path, one UI flow.
2. Separate display-name and username dialogs. More clicks and two nearly
   identical mutation paths. Rejected.
3. Inline row editing. More transient state and validation in the list. Rejected.

### Reset-code hardening

1. **Keep the current service and add authorization, rate limiting, lookup hash,
   and concurrency token (selected).** Preserves the operator recovery command
   and the existing UI contract.
2. Replace the reset page with an HTTP form endpoint. Better client-IP capture,
   but a large public-form rewrite outside this change. Rejected.
3. Add an administrator-set password shortcut. Contradicts the reset-code model
   and the separation intended by ANA-002. Rejected.

## Selected Design

### User details update

- Add `User.ChangeDisplayName(string)` and
  `UserIdentity.ChangeUsername(string)` with non-empty validation.
- Add `IUserManagementService.UpdateUserAsync(Guid targetUserId, string
  displayName, string? username, CancellationToken)`.
- Trim and limit both values to 255 characters. A local username is required
  when the target has a local identity and the caller supplies one.
- Reject a username change when the target has no local identity. A display
  name change still succeeds.
- Compare usernames case-insensitively within the realm, excluding the current
  identity. The existing filtered unique index remains the final guard; the
  service maps its unique-violation exception to the same user-facing error as
  create.
- A username change rotates the security stamp and revokes all sessions for the
  target. A display-name-only change does not.
- Audit `UserDisplayNameChanged` and `UserUsernameChanged` in the same
  transaction as the update. Metadata includes target user, old/new values.
- The Users detail footer gets **Edit User**. The dialog has Display Name and
  Username. Username is disabled with a directory-owned explanation for
  LDAP-only users. A self username change signs the administrator out after
  success; a self display-name change keeps the session.
- No password field is added to this dialog.

### Reset-code issuance

- The interactive path becomes
  `GenerateResetCodeAsync(Guid targetUserId, string? clientIp,
  CancellationToken)`.
- It validates the live admin session through `ISessionAuthorizationGuard`
  (admin + fresh MFA) and `IAdminActionAuthorizationService`, then confirms the
  admin is enabled and still an administrator in the database. Denials write
  `PasswordResetCodeGeneratedDenied` with a safe reason.
- Generation rate limiting moves into the service. The limiter key is
  `admin:{adminUserId}` so a Blazor circuit without an HTTP request cannot
  bypass or collapse all administrators into one key. The default limit remains
  20 generations per 15 minutes, block 15 minutes. The count is recorded and
  durably persisted before a code is created; a persistence failure aborts the
  issuance, so no plaintext code is ever hidden by a later failure.
- A generation invalidates every unused code for the user in the same
  transaction before inserting the new row.
- Code issuance, previous-code revocation, and the success audit share one
  transaction.
- The existing operator path remains a separate method,
  `GenerateOperatorResetCodeAsync(Guid adminUserId, Guid targetUserId,
  string? purpose, CancellationToken)`. It is used by `recover-admin`, does not
  require an HTTP session, and does not consume the interactive generation
  limit. It still validates enabled administrator and local identity.
- `PasswordResetCodeGenerated` records the target, purpose, admin actor, and
  source IP; it never records the plaintext code.

### Reset-code consumption

- `ConsumeResetCodeAsync(string code, string newPassword, string? clientIp,
  CancellationToken)` enforces the IP-keyed consumption limit at entry. A
  blocked attempt writes `PasswordResetCodeConsumeFailed` with outcome
  `RateLimited` and returns a generic failure message.
- Normalize a missing IP to `unknown`; never skip the limiter because the
  source is unavailable.
- Validate the password policy before touching the database.
- Find the code by a new `CodeLookupHash` (SHA-256 of the high-entropy
  plaintext, hex). Legacy rows with a null lookup hash fall back to the current
  scan once, then receive the lookup hash when consumed.
- Verify the ASP.NET Core `PasswordHasher` hash after lookup.
- Re-read the matched row inside a transaction and update the password, rotate
  the user's security stamp, mark the code used, and write
  `PasswordResetCodeConsumed` in one `SaveChanges`. A concurrency token on
  `PasswordResetCode` makes the second concurrent consumer fail with a safe
  "already used" result.
- Failed attempts write `PasswordResetCodeConsumeFailed` with a reason
  category and no code material. Success clears the durable consume block on a
  best-effort basis after commit; a clear failure is logged and does not
  invalidate the completed password change.
- Consumption still preserves MFA and unused recovery codes (ANA-002).

### Data model

Add to `PasswordResetCode`:

- `CodeLookupHash string?` (max 64, lowercase SHA-256 hex). Unique filtered
  index where non-null.
- `ConcurrencyToken Guid` (EF concurrency token), regenerated by `MarkUsed` and
  by legacy lookup-hash adoption.

One migration adds both columns and the filtered unique index. Existing rows
get `CodeLookupHash = NULL` and a default concurrency token. No data is deleted.

### UI

- Users page: **Edit User** dialog and action-lock coverage. Remove the
  page-level generation rate-limit code because the service now owns it.
- Password reset page: remove the page-level consumption rate-limit code. Keep
  the code, new-password, and confirmation fields and the one-time success
  state.
- Reset-code dialog and copy behavior are unchanged.
- Error text remains generic for rate-limited and invalid-code cases.

## Testing

- `AdminUserManagementServiceTests`: display-name change for local and LDAP
  users, username change and case-insensitive duplicate rejection, LDAP-only
  username rejection, audit events, session revocation, stale-MFA denial.
- `AdminPasswordResetServiceTests`: service-level admin/fresh-MFA denial,
  generation rate limit and persistence failure, atomic issuance plus old-code
  revocation, lookup-hash lookup, legacy fallback, concurrency-token single use,
  failed-consumption audit, success audit, rate-limit clearing.
- `UserActionLockTests`: Edit User locks before the first await and releases on
  success, failure, and MFA cancel; self username change redirects to sign-out.
- Render/contract tests: Edit User dialog fields, LDAP username read-only state,
  no direct password field, reset-code dialog still one-time.
- `PasswordResetTransitionLockTests`: consume uses the service-owned limiter and
  still rejects a stale second submit without a second consumption.
- Run targeted tests during each task; run the full test project before commit.
  Build with warnings as errors as the repository already configures.

## Rollout

- Source and migration are committed to `main`; no VM deployment in this task.
- The migration is additive and nullable for lookup hashes, so old reset codes
  remain consumable through the legacy fallback.
- If the change is rolled back after code issuance, old code paths still read
  the existing hash column; the added columns are inert. Do not drop the
  columns during a rollback.

## Risks

- Client-IP capture in an interactive Blazor circuit can be missing. Consumption
  uses the explicit `clientIp` passed by the page and falls back to `unknown`;
  generation is keyed by administrator ID so it remains enforceable.
- A legacy reset code is still consumable by the fallback scan until it is
  replaced or expires. This is deliberate compatibility, not a second code
  path for new issuances.
- The additive migration must be applied before the new Web build runs against
  an existing database. The deployment step is intentionally out of scope.
