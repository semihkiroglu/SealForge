# First administrator from the host TUI

Remove browser-side account creation and setup codes. The host operator
creates the first Local administrator; the existing browser MFA enrollment
page remains the only interactive MFA setup UI.

## Approach

- All-terminal setup would duplicate enrollment and recovery UI and depend on
  SSH terminal rendering. Keep the TUI limited to account creation.
- The TUI invokes an interactive `setup-admin` command inside the Web
  container. The command reads the password without echo. It never accepts a
  password in arguments, environment variables or a file.
- Create the Local identity, unenrolled MFA state, bootstrap marker and audit
  record in one transaction. Refuse to bootstrap an initialized or restored
  database, even if its existing administrator is disabled.
- The browser shows an operator notice before provisioning. After the first
  password login, reuse `/mfa-reenroll` for QR, verification and recovery codes.
  Recheck eligibility at the write boundary and do not overwrite another
  completed enrollment. After displaying recovery codes, sign out and require
  a normal password-plus-TOTP login. Remove the old cookie-upgrade route.
- Do not change the regular account recovery command, introduce an HTTP
  bootstrap endpoint, add a schema migration, merge into `main` or deploy.

## Checks

1. Verify the command and TUI first-run/retry paths; reject non-interactive
   input without writing any data.
2. Use disposable PostgreSQL to exercise protection of stored credentials,
   duplicate/racing bootstrap attempts and refusal after restore/initialization.
3. Verify the login notice, removal of the old HTTP routes, enrollment
   completion and rejection of stale enrollment actions. Build and run related
   .NET and installer tests locally.
