# Searchable principals, health status, and display time zone

## Intent

Reduce friction when selecting owners and signing principals, make health status easier to scan, and show timestamps in an administrator-configured time zone without changing UTC storage.

## Goals

- Make user and client selection searchable wherever a specific identity is selected.
- Keep user labels identifiable across all active authentication realms.
- Standardize health-card badges and show the worst live health-check status on Dashboard.
- Keep the admin-only health warning list separate from Dashboard status.
- Store timestamps as UTC instants and format all user-visible timestamps in one application-wide IANA time zone.
- Use `UTC` until an administrator changes the application-wide display zone in Runtime Settings.
- Simplify Signing Permission creation while preserving current authorization and edit behavior.

## Non-goals

- Add per-user time-zone preferences.
- Change API timestamp representations or database timestamp values.
- Add multi-token support.
- Remove the persisted Signing Permission name field.
- Deploy to the VM or access the SealForge database directly.

## Constraints

- Runtime settings use the existing database-backed `RuntimeConfigurationService`.
- The TUI manages deployment configuration but does not directly write application database rows.
- Do not configure the display zone through deployment environment variables. Use `UTC` until an administrator saves a Runtime Settings value.
- Dashboard is available to authenticated users. Health warnings remain admin-only and must not leak through Dashboard.
- Existing Signing Permission edit behavior must continue to allow disabling permissions and handling stale certificates.
- Commits must include `[skip ci]`. No VM deployment without explicit approval.

## Approaches

1. **Application-wide database setting with a UTC fallback — selected.** The application starts with `UTC`. Runtime Settings stores administrator changes in the existing runtime configuration table and applies them immediately. One formatter converts UTC instants for UI and exports. This matches the requested global policy without environment variables, user-profile state, or schema changes.
2. **Per-user time zones.** This gives each operator control but requires profile state, user-facing controls, and more conversion paths. It conflicts with the requested application-wide setting.
3. **Container `TZ` only.** This is small but cannot change display behavior dynamically from Runtime Settings and leaves formatting dependent on process-local defaults.

## Design

### Principal selection

- Replace Create Client and client-detail owner `MudSelect` controls with searchable autocomplete controls.
- Use one searchable, type-labeled principal autocomplete in the Signing Permission dialog instead of separate User/Client radios and selectors.
- Keep existing owner and job-owner filters searchable.
- Build user labels from `DisplayName` and an active identity username across realms. If a client has an owner, show its owner identity as owner context; do not invent a client username because `ApiClient` has no username field.
- Filter out deleted or disabled identities when choosing the username. Preserve deterministic selection when one user has multiple active realm identities.

### Health

- Remove `Platform health` and `Signing readiness` section headings. Keep each card's own label.
- Let card labels wrap safely. Place status badges below labels when the row cannot fit; do not let labels overlap badges.
- Move `Last checked` into the Health page's descriptive text area, away from Refresh controls.
- Use `Healthy`, `Warning`, and `Unhealthy` for reported status badges. Map `Degraded` to `Warning`; retain a clear `Not reported` state when data is absent.
- Dashboard derives its badge from the worst live health-check status. It does not combine the separate admin-only Health warning list.
- Use title case for Health detail-dialog titles.

### Time-zone display

- Add a validated IANA time-zone runtime setting with `UTC` as its application fallback.
- Use `UTC` until the administrator saves a time-zone value in Runtime Settings. Do not add a time-zone environment variable.
- Add a Runtime Settings control to select any available system time zone. Saving it writes the runtime configuration row and updates the current snapshot immediately.
- When no database row exists, use `UTC`. Once an administrator saves a value, the database value controls display.
- Convert all user-visible UI timestamps and administrative exports using the configured zone. Include an offset in exported timestamps so repeated or daylight-saving times remain unambiguous. Name the export field `OccurredAt`, not `OccurredAtUtc`.
- Interpret time inputs without an explicit zone or offset as wall-clock values in the configured application zone, never the browser or host process zone. Convert them to UTC before persistence.
- Date-only inputs mean midnight at the start of the selected local date. Audit date ranges cover whole local dates and convert their boundaries to UTC.
- Reject nonexistent local times during daylight-saving transitions. For ambiguous local times, use the standard-time offset.
- Keep database writes, raw API timestamps, and machine logs in UTC. Keep date-range filtering based on UTC instants, converting selected local-day boundaries through the configured zone.
- Do not rewrite existing timestamp data or add a database schema migration.

### Signing Permissions

- Remove the manual Name input from creation. Generate the required stored name from selected principal and certificate labels.
- Keep the stored name unchanged when editing an existing permission.
- Add a disabled Token selector showing the sole enabled registered token, when present. Select it automatically.
- Limit certificate choices to that token. Keep stale existing selections visible during edit so administrators can disable or repair them.
- If no usable token or eligible certificate exists, show a warning and disable Create, matching New Job's unavailable-permission behavior.
- Remove Enabled control from creation; new permissions remain enabled by default. Keep Enabled available when editing.
- Preserve fresh-MFA checks, action locks, and fail-closed service validation.

## Acceptance checks

- Create Client and client-detail owner selection are searchable.
- Signing Permission selection searches users and clients together, clearly labels each type, and shows usernames from all active realms.
- Health cards have no section headings, badges use canonical labels, and dashboard status reflects the worst health check.
- Health warnings remain restricted to the admin Health page.
- Health timestamps, other displayed timestamps, user-entered times, and administrative exports use the configured zone; persistence and raw API timestamps remain UTC.
- The application defaults to `UTC`; Runtime Settings can change the zone without restart.
- Signing Permission create is blocked with a warning when no usable token/certificate exists; edit can still disable stale permissions.
- Relevant UI, runtime configuration, installer, and export tests pass. Final build and test verification runs after code changes are integrated.
