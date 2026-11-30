# Tokens Registration Loading State

## Intent

Do not show “No signing token is registered” while the registration query is still running. Show a loading state while registration and, when present, worker status load.

## Approaches

- **Selected — distinguish registration lookup from token status loading.** Keep the empty state for a completed lookup with no registration. Show loading while the lookup is pending, and while a found registration is waiting for its status and row data. Disable Add until the lookup completes. This matches the requested empty-state timing without delaying the empty view for worker calls.
- **One loading state for all page initialization.** Simple, but a genuinely unregistered page waits for worker and admin-status calls before showing its empty state.
- **Leave the empty state conditional unchanged.** Rejected; it treats “not loaded yet” as “not registered.”

## Design

Track whether registration lookup completed separately from whether registered-token row data is ready. Initially show a loading message. After the registration query resolves to no token, show the existing empty state immediately. If a registration exists, show loading until worker status and key-access data produce the row. Keep Add disabled while registration is unknown.

Do not change registration, PKCS#11, database, or worker behavior. Keep existing empty-state copy and registered-token row.

## Verification and delivery

Build the Web project and inspect the diff. Per the requested flow, do not run tests. Commit and push to `main`, then deploy only the Web service and verify `/login`, `/health`, the deployed artifact, and Worker mount.
