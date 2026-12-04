# Health status and form clarity implementation plan

## Outcome

Implement the approved design in `docs/archive/superpowers/specs/2026-11-30-health-forms-and-status-contract-design.md`.
Keep ASP.NET health statuses internal, publish `Warning` for `Degraded`, treat an unenrolled token as neutral `NotConfigured`, clarify required fields, and group searchable Signing Permission principals.

## Exclusions

- No new health enum, schema change, or direct database access.
- No changes to authentication, authorization, signing permission rules, token enrollment, or TSA requirements.
- No tag or release.
- Commit, push to `main`, and VM deployment are authorized after the follow-up user instruction.
- Work on the existing `main` worktree; create no branch or worktree.

## Tasks

### 1. Add Health regression tests first

Likely files:

- `tests/SealForge.Tests/HealthEndpointIntegrationTests.cs`
- Existing Worker token health-check and warning-service tests
- `tests/SealForge.Tests/HealthDashboardUiTests.cs`

Cover the API `Warning` mapping, neutral `NotConfigured` token state, no warning or aggregate degradation for an absent token, neutral TSA state before enrollment, and visible TSA failure after registration. Run focused tests and confirm new expectations fail before changing production code.

### 2. Implement Health behavior and API contract

Likely files:

- `src/SealForge.Web/HealthChecks/WorkerTokenHealthCheck.cs`
- `src/SealForge.Application/Services/HealthWarningService.cs`
- `src/SealForge.Web/Program.cs`
- `docs/api.md`
- `docs/operations.md`

Keep `HealthStatus.Degraded` internally. Map it explicitly to `Warning` in minimal and detailed `/health` responses. Keep HTTP codes unchanged. Return `NotConfigured` only for the expected absent-token component state; preserve independent faults and signing readiness `Blocked`. Update canonical API examples and operations guidance.

### 3. Update Health UI and layout

Likely files:

- `src/SealForge.Web/Components/Pages/Admin/Health/Index.razor`
- `src/SealForge.Web/Components/Pages/Admin/Health/HealthCardDetailsDialog.razor`
- `src/SealForge.Web/Components/Pages/Dashboard.razor`
- `src/SealForge.Web/wwwroot/app.css`
- `tests/SealForge.Tests/HealthDashboardUiTests.cs`

Show `Warning` for degraded entries and neutral `NotConfigured` for an absent token. Keep TSA neutral before enrollment and report registered-token TSA faults. Place `Last checked` on a separate line directly below the description. Keep full card titles on one row and badges below them. Preserve Dashboard's separation from admin warnings.

### 4. Mark existing required form fields

Likely files:

- `src/SealForge.Web/Components/Pages/Login.razor`
- `src/SealForge.Web/Components/Pages/PasswordReset.razor`
- `src/SealForge.Web/Components/Pages/Profile.razor`
- `src/SealForge.Web/Components/Shared/MfaTotpCodeInput.razor`
- `src/SealForge.Web/Components/Shared/MfaEnrollmentPanel.razor`
- `src/SealForge.Web/Components/Pages/Admin/Users/Index.razor`
- `src/SealForge.Web/Components/Pages/Admin/ApiClients/Index.razor`
- `src/SealForge.Web/Components/Pages/Admin/LdapRealms/Index.razor`
- `src/SealForge.Web/Components/Pages/Admin/SigningAssignments/Index.razor`
- `src/SealForge.Web/Components/Pages/Jobs.razor`
- `src/SealForge.Web/Components/Pages/Admin/Tokens/Index.razor`
- Relevant existing UI contract tests

Add one visible trailing `*` only where existing validation requires a value, including conditional LDAP credentials and password confirmation. Label required file selection accessibly. Do not change validation or mark optional/search/read-only fields. Test that MudBlazor does not add duplicate indicators.

### 5. Group Signing Permission principal suggestions

Likely files:

- `src/SealForge.Web/Components/Pages/Admin/SigningAssignments/Index.razor`
- Existing Signing Permission UI contract tests

Keep the searchable autocomplete, group results under `User` and `API client`, and remove type suffixes from option labels. Preserve name, username, and category matching, selected values, query prefill, and generated permission names.

### 6. Remove misleading generic token wording

Likely files:

- `src/SealForge.Web/HealthChecks/WorkerTokenHealthCheck.cs`
- `src/SealForge.Web/Components/Pages/Admin/Health/Index.razor`
- Other generic token messages found by a final `physical` search
- Focused wording contract tests, if existing coverage fits

Use “token” or “signing token” for generic requirements. Retain “physical” only when describing actual hardware.

### 7. Verify acceptance criteria

Run focused Health, form, and Signing Permission tests; then run repository verification from `docs/testing.md` when Docker is available. Run `git diff --check`, inspect the complete diff, and report any verification blocked by the environment. Do not access the project database or deploy.

## Risks

- Expected missing-token behavior must not hide independent module, tool, or registered-token TSA failures.
- MudBlazor may render an automatic required indicator; each label must show exactly one star.
- Full verification requires Docker and PostgreSQL Testcontainers.
