# Health status and form clarity

## Intent

Make Health presentation and reporting consistent, avoid treating an unenrolled token as a fault, clarify required form fields, and reduce selection errors.

## Goals

- Keep ASP.NET `HealthStatus` as the internal health-check contract.
- Publish `Warning` instead of ASP.NET `Degraded` in `/health`, Health UI, and product documentation.
- Report an unenrolled token as `NotConfigured`, without warning severity or aggregate degradation.
- Keep token signing readiness explicitly blocked until configuration is complete.
- Document `/health` values, response examples, and HTTP status behavior.
- Make required fields consistently visible without changing existing validation rules.
- Improve Health card spacing and Signing Permission principal selection.
- Remove misleading `physical` wording from generic token messages.

## Non-goals

- Add a SealForge health-status enum.
- Replace ASP.NET health checks or alter ASP.NET's internal enum.
- Change authentication, authorization, signing permissions, token enrollment, or TSA requirements.
- Add database schema changes, access the SealForge database directly, or change stored data.
- Create a tag or release; commit, push, and VM deployment remain separate delivery steps.

## Constraints

- Preserve `HealthStatus.Healthy`, `HealthStatus.Degraded`, and `HealthStatus.Unhealthy` inside ASP.NET health checks.
- Do not publish `Degraded` as a product/API status value.
- Use existing typed status data and explicit string mapping; do not introduce a parallel enum.
- Keep English UI and repository documentation.
- Mark fields required only when existing validation already requires them.
- Conditional fields show `*` only while their existing required condition applies.
- Required-marker changes must not add validation or make optional fields mandatory.
- Preserve authorization, fail-closed checks, accessibility, and existing form workflows.

## Approaches

1. **Map ASP.NET statuses at product boundaries — selected.** Keep ASP.NET's health-check implementation and map `Degraded` to the public/UI string `Warning`. Derive component-level `NotConfigured` from existing token status data. This avoids a new enum and preserves health-check aggregation and HTTP semantics.
2. **Add a SealForge status enum.** This could make internal names match product labels, but duplicates ASP.NET's status type and requires mapping at every health-check boundary. The user rejected a new enum.
3. **Replace ASP.NET health checks with a custom aggregator.** This could remove all internal `Degraded` references, but duplicates framework aggregation and HTTP mapping. The user chose to keep ASP.NET behavior.

## Design

### Status contract

- Aggregate statuses are `Healthy`, `Warning`, and `Unhealthy`.
- Component status may additionally be `NotConfigured` when a feature is intentionally absent.
- `NotReported` remains a UI description for missing telemetry. It is not equivalent to `NotConfigured` and must never imply `Healthy`.
- Map ASP.NET `HealthStatus.Degraded` to the string `Warning` in the anonymous and authenticated `/health` responses.
- Map component `HealthStatus.Degraded` to `Warning` in authenticated component details.
- Do not add `NotConfigured` to the top-level aggregate. An unconfigured optional signing component does not make the Web service unhealthy.
- Keep HTTP behavior: `Healthy` and `Warning` return `200`; `Unhealthy` returns `503`. Rate-limited API keys may still receive `429`.
- Use `docs/api.md` as the canonical response contract, with `docs/operations.md` linking to it.
- Document expected responses for healthy, warning, unhealthy, and unconfigured-token cases.

When no token is registered:

- The Token card and authenticated `token-health` component report `NotConfigured` with a neutral appearance.
- The internal token health check does not return `Degraded` solely because registration is absent.
- Do not emit `TOKEN_NOT_REGISTERED` or `TOKEN_NOT_CONFIGURED` warnings for this expected state.
- Do not require or warn about TSA readiness before token enrollment. Show TSA as not required until a token is registered.
- Keep signing readiness `Blocked`; this is separate from operational service health.
- A configured module that is missing or unloadable, unavailable signing tools, and other independent faults remain reportable.
- Once a token is registered, missing or unreachable mandatory TSA remains an error.

`Warning` describes nonfatal attention states already represented by `Degraded`, such as disk usage reaching its configured threshold or stale worker leases. `Unhealthy` remains for checks whose current result is `Unhealthy`. This change does not silently recategorize existing component failures.

### Health page

- Render `Last checked` on its own line directly below the page description, not in the page header or health cards.
- Keep each full card title on one header row and place its badge below the title.
- Preserve complete titles such as `Timestamp authority`; do not shorten labels for layout.
- Show `NotConfigured` states neutrally, distinct from `NotReported`.
- Keep Dashboard's worst live health-check summary separate from admin-only Health warnings.

Sketch:

```text
Timestamp authority
[Not configured]
Not required until a token is registered.
```

### Token wording

- Replace generic “physical signing token” wording with “signing token” or “token”.
- Keep “physical” only in text that specifically describes physical hardware, such as USB setup.
- Review generic Health warnings, Worker health descriptions, token details, and token enrollment errors.

### Required form labels

- Add one visible trailing `*` to every field required by existing form/action validation.
- Keep current validation behavior unchanged.
- Include shared login/MFA, password reset/profile, user and client creation, LDAP create/edit/test, Signing Permission, job submission, token PIN, and token re-enable forms.
- Include required file selection with an explicit accessible field label.
- Mark conditional LDAP bind credentials and password confirmation only when their existing condition makes them required.
- Do not mark search/filter controls, optional settings, generated values, read-only values, or optional credentials.
- Ensure MudBlazor's automatic required indicator does not create duplicate stars.

### Signing Permission principal selector

- Keep one searchable autocomplete; the current repository already uses this control.
- Group suggestions under `User` and `API client` headings.
- Remove `(user)` and `(client)` suffixes from displayed values.
- Keep search matching principal names, usernames, and category names.
- Preserve selected values, prefilled query behavior, and generated permission names.
- Preserve existing authorization and validation.

## Acceptance checks

- No public `/health` response or product documentation lists `Degraded`.
- API/UI report `Warning` for existing degraded checks.
- No registered token reports component `NotConfigured`, produces no token warning, and does not lower aggregate status.
- Signing readiness remains `Blocked` until token enrollment and all required signing configuration are ready.
- TSA is neutral and not required before token enrollment; registered-token TSA failures remain visible.
- `/health` examples document aggregate and component status values and HTTP codes.
- Health page has a separate last-checked line and non-overlapping title/badge layout.
- Generic token messages no longer claim a physical token is required.
- Existing mandatory form fields show exactly one trailing `*`; optional fields do not.
- Signing Permission suggestions are searchable and visibly grouped by principal type.
- Focused tests cover Health API serialization, Health UI status cases, warning suppression, field markers, and selector grouping.
