# Admin User Edits and Password Reset Hardening Plan

Design: `docs/archive/superpowers/specs/2026-12-02-admin-user-edits-and-password-reset-hardening-design.md`

## Acceptance criteria

- Admins can edit display name for any live user and local username for users
  with a local identity. LDAP usernames stay read-only.
- No administrator-set password path exists. Reset code remains the only
  password reset mechanism for another local user.
- Reset-code generation validates live admin/fresh MFA at the service boundary.
- Generation and consumption rate limits are enforced by the service, including
  durable block writes.
- Code issuance, previous-code revocation, and audit are one transaction.
- Consumption is atomic, single-use under concurrency, audited on success and
  failure, and uses a lookup hash instead of scanning every active code.
- Existing reset codes remain consumable through a legacy fallback.
- UI, unit, render, and focused regression tests pass. Full test suite passes
  before commit.
- No VM deploy. Only owned files are staged and pushed to `main`.

## Tasks

### 1. Baseline and working-tree guard

- Record `git status`, current `main` head, and the modified files owned by the
  other agent.
- Do not edit `Dashboard.razor`, `Jobs.razor`, `Jobs.razor.css`, or
  `Notifications.razor`.
- Run a baseline build with `PATH=/home/semih/.dotnet:$PATH`.

Check: baseline build result and exact dirty-file list.

### 2. Domain and schema for reset codes

Files:
- `src/SealForge.Domain/Entities/PasswordResetCode.cs`
- `src/SealForge.Domain/Entities/User.cs`
- `src/SealForge.Domain/Entities/UserIdentity.cs`
- `src/SealForge.Infrastructure/Persistence/Configurations/EntityConfigurations.cs`
- migration + model snapshot

Changes:
- Add `CodeLookupHash`, `ConcurrencyToken`, lookup-hash setter, and token
  rotation in `MarkUsed`.
- Add `User.ChangeDisplayName` and `UserIdentity.ChangeUsername`.
- Configure max length, filtered unique index, and concurrency token.
- Add additive migration.

Check: `dotnet build`; domain/entity tests if present.

### 3. Admin user update service

Files:
- `src/SealForge.Application/Interfaces/IUserManagementService.cs`
- `src/SealForge.Web/Services/AdminUserManagementService.cs`
- `src/SealForge.Application/Interfaces/IAuditService.cs`
- unit tests and test doubles

Changes:
- Add `UpdateUserAsync`.
- Validate display name/username, local identity, uniqueness, length.
- Audit display-name and username changes atomically.
- Rotate stamp and revoke sessions only for username changes.
- Handle the filtered unique index race.
- Add audit event constants.

Check: new service tests plus existing `AdminUserManagementServiceTests`.

### 4. Harden reset-code issuance

Files:
- `src/SealForge.Web/Auth/AdminPasswordResetService.cs`
- `src/SealForge.Application/Interfaces/IAuditService.cs`
- unit tests

Changes:
- Add service-boundary admin/fresh-MFA authorization and denial audit.
- Add generation rate limit with `admin:{id}` key and durable persistence before
  issuance.
- Make issuance + old-code revocation + audit atomic.
- Add operator issuance method for `recover-admin`.
- Use lookup hash on new codes.
- Record source IP/purpose without plaintext.

Check: issuance, denial, rate-limit, persistence-failure, old-code revocation,
and operator-path tests.

### 5. Harden reset-code consumption

Files:
- `src/SealForge.Web/Auth/AdminPasswordResetService.cs`
- unit tests

Changes:
- Enforce IP-keyed consumption limit and failure audit.
- Look up by SHA-256 lookup hash, legacy fallback.
- Verify password hash, re-read in transaction, update password/stamp, mark
  used, audit, commit.
- Handle concurrency conflict as already used.
- Clear durable block after success; log clear failures.
- Preserve MFA/recovery behavior.

Check: success/failure/audit/rate-limit/legacy/single-use tests.

### 6. CLI recovery path

Files:
- `src/SealForge.Web/Auth/AdminRecoveryCommand.cs`
- recovery tests

Changes:
- Call `GenerateOperatorResetCodeAsync`.
- Keep MFA re-enrollment, recovery-code removal, and security-stamp behavior.
- Remove duplicated code/audit work if the operator service already audits.
- Preserve output and exit behavior.

Check: `AdminRecoveryCommandTests` and doc contract tests.

### 7. Admin Users UI

Files:
- `src/SealForge.Web/Components/Pages/Admin/Users/Index.razor`
- `tests/SealForge.Tests/UserActionLockTests.cs`
- UI contract tests and test doubles

Changes:
- Add Edit User dialog, fields, validation, MFA gate, lock, refresh, status.
- LDAP-only username disabled with explanation.
- Self username change redirects to sign-out.
- Remove page-level reset-code generation rate-limit calls.
- Update `IUserManagementService` doubles.

Check: render/contract and action-lock tests.

### 8. Password reset UI

Files:
- `src/SealForge.Web/Components/Pages/PasswordReset.razor`
- `tests/SealForge.Tests/PasswordResetTransitionLockTests.cs`

Changes:
- Remove page-level limiter/persistence calls.
- Pass client IP to the service.
- Keep submit lock, success view, and field validation behavior.

Check: transition lock and required-form tests.

### 9. Documentation and test stabilization

Files:
- `docs/security-model.md`
- `docs/operations.md` if behavior text changes

Changes:
- Document service-level reset authorization, per-admin generation limit,
  lookup hash, concurrency protection, and legacy fallback.
- Keep no-secret wording.

Check: docs contract tests.

### 10. Verification and delivery

- Run focused tests after each task.
- Run full test project.
- Review diff for the four other-agent files; confirm untouched.
- `git add` only owned files.
- Commit with a conventional message.
- Push `main` only if it is still based on the remote head; if the remote moved,
  rebase/stash safely without touching the other agent's dirty files, or stop
  and report.
- No VM deploy.

Check: build, test output, `git show --stat`, pushed exact SHA.

## Risks and rollback

- Additive migration is not applied in this task. An older Web build can run
  against the extra nullable columns.
- A rollback after new issuance leaves lookup/concurrency columns unused; do not
  drop them.
- If full tests fail only in the other agent's dirty pages, do not edit those
  pages; report the exact failure and keep our commit scoped.
