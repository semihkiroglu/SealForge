# Realms provider and lifecycle design

## Intent

Manage authentication realms through one provider-neutral screen. LDAP, including Active Directory over LDAP, is the only external provider implemented. A realm's displayed name and LDAP endpoint can change without creating new application accounts or moving their identities.

## Approach

Persist an explicit provider type and keep the LDAP implementation and settings typed. A UI-only change would leave the implicit LDAP behavior in authentication. A plugin registry or provider-independent settings schema would introduce abstractions without a second provider to validate them.

- Use `AuthRealm.Id` for realm selection, relationships, and mutations. `AuthRealm.Name` is the only realm name in the current model, schema, and UI. It keeps the value previously stored as `DisplayName`. Drop the old technical name; do not add a `VisibleName`, second name, or alias. The built-in `Local` realm is protected by type, not its label. Unsupported providers must never become a local or LDAP fallback.
- Keep one availability setting: `Enabled`. List only enabled, supported, non-deleted realms at login. Do not promote previously hidden realms to enabled when carrying data forward.
- Use a generic `Add` menu and show only LDAP today. Keep provider fields in the add and details forms, not the generic list. Use short inline help where necessary, without field info icons.
- Allow changes to the LDAP realm name, host, port, bind identity, and bind secret while accounts are linked and the realm is enabled. Keep Base DN and Search Filter read-only. Check a changed connection before saving. Never send a stored bind secret to a changed destination implicitly. Keep existing identity links; a connection check does not establish that a destination is the same directory.
- Delete the realm from active use, including direct login by its old ID. The confirmation reports the impact without describing persistence mechanics. Remove the realm's application identities; delete SealForge accounts with no other remaining identity using the normal account deletion rules. Keep accounts with identities in other realms and revoke affected sessions. Preserve audit and job history. Do not change accounts in the external directory.
- Protect administrator access and the built-in realm. Require fresh MFA at the service boundary. Persist mutations and their audit records together and never disclose bind secrets.

## Delivery

Use the current schema without compatibility aliases, name-based lookups, or old and new code paths in parallel. Support fresh installations; retained test data can be adjusted once instead of adding an ongoing compatibility layer. Do not reset a running environment as part of this work.

Verify installation and migration with disposable fixtures, provider dispatch and recovery, LDAP edits and deletion, and the admin UI. The `main` integration follows independent verification and maintainer review.
