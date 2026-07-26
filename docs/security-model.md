# SealForge Security Model

## Overview

SealForge uses a **component-isolation** security model. Each Docker Compose service has defined boundaries on which secrets, cryptographic material, and tools it may access.

## Security Boundaries

| Component | Can access | Must NOT access |
|-----------|-----------|----------------|
| `reverse-proxy` | HTTPS certificates (cert + private key), public URLs | Token PIN, PKCS#11 module, Jsign, signing private keys, worker secrets |
| `sealforge-web` | REST API, Admin UI state, PostgreSQL (jobs, audit, users, config), SecretProtector key (`sealforge_protector_key`), **public TLS metadata only** | Token PIN, PKCS#11 module, Jsign, **TLS private key**, signing private keys, artifact internals |
| `sealforge-worker-jsign` | Jsign executable, PKCS#11 middleware, token PIN file, trust certificates, artifact storage, **signing private keys (via PKCS#11 token)** | Public network ports, Admin UI, API key creation, SecretProtector key, **TLS private key** |
| `postgres` | Jobs, audit, users, API clients, signing assignments, config | Token PIN, private keys (TLS or signing), artifact content |

## PIN / Secret Protection

- **Token PIN must never** be stored in: database, appsettings, environment variables, Web/API memory, Admin UI state, logs, audit records, or API responses.
- The PIN is provided to the worker only via a **read-only file mount** (`/run/secrets/token_pin`).
- The PIN file must be **owner-only readable** (`chmod 0400`) and owned by the container's non-root user (UID 1654).
- The `PlainFileSecretProvider` enforces this by rejecting group/other-readable files.

## Token / Key Protection

- Private keys are never exported. Key selection uses certificate thumbprint.
- If PKCS#11 access reports an error (physical, PIN, session, provider), the affected key access instance enters **admin-review soft-lock**.
- The soft-lock blocks all signing using that key access instance, including automatic and manually approved signing.

## Artifact Protection

- Signed artifacts are **not downloadable** unless signing, timestamping, and verification all succeed.
- Unverified output is never exposed to download.
- Failed, cancelled, verify-failed, and partially processed artifacts are cleaned per retention policy.

## API Security

- No synchronous `sign-and-wait` endpoint.
- Status responses must not include `downloadAvailable` or `downloadUrl` convenience fields.
- API clients authenticate via `Authorization: Bearer <api-key>` only.
- API key authentication success/failure, malformed or missing Bearer credentials, rate-limit rejection, and IP allowlist rejection are recorded as access events.

## Realm-Based Interactive Authentication

- Interactive authentication is selected per `AuthRealm` record; there is no global local/LDAP mode switch.
- The built-in `local` realm is created/verified during startup and must remain enabled and visible on the login screen.
- The login page lists only realms where both `Enabled` and `LoginEnabled` are true. The selected realm ID is passed to the server and is revalidated before authentication.
- Local identities authenticate with an ASP.NET Core password hash. LDAP identities are explicit records linked to an existing SealForge user and carry a distinguished name, never a directory password.
- LDAP login requires the existing user and identity to be enabled, then delegates the bind to `ILdapAuthenticator`. The default provider fails closed when LDAP is unavailable; no local-password fallback is attempted.
- LDAP users are not auto-provisioned, and local/LDAP identities are never merged by username or email. LDAP group membership is not converted into SealForge roles; authorization remains owned by the local `User` record.
- Password login for every realm requires an enrolled and valid TOTP code. LDAP recovery-code login is rejected in V1 so recovery cannot bypass LDAP availability checks.
- Realm ID and name are included in successful interactive-session claims and audit metadata. LDAP bind settings/secrets are never sent to the login UI.

## Audit and Access Events

- Security audit events are stored in PostgreSQL `audit_events`.
- Worker signing lifecycle events are audited for signing attempt start, sign/timestamp/verify success or failure, final ready-for-download completion, token soft-lock, and jobs blocked by token/key state.
- High-volume API/access activity is stored separately in PostgreSQL `access_events`.
- `GET /api/v1/signing-jobs/{jobId}` polling is recorded as access activity, not skipped.
- Access events include endpoint, method, status, source IP, request id, API client id when authenticated, job id, and client correlation id when available.
- Audit/access records must not contain API keys, passwords, token PINs, TOTP secrets, recovery codes, setup codes, LDAP bind secrets, request bodies, private keys, or artifact contents.
- Admin password reset code generation (by admin) and consumption (by user) are audited with structured audit records.
- Admin MFA reset is audited via IAuditService; stale-MFA denials are recorded as `MfaResetDenied` with denial reason.
- Admin high-risk actions denied due to stale MFA are audited as `PasswordResetCodeGeneratedDenied`.
- Artifact retention sweeps are audited with system-level `RetentionSweepStarted`/`RetentionSweepCompleted` events carrying deletion/expiry/stale counts; sweep failures are recorded as `RetentionSweepFailed`.
- Interactive password login success and failure are audited as `InteractiveLoginSuccess`/`InteractiveLoginFailure` with reason metadata.
- TOTP validation failures and missing TOTP are audited as `InteractiveLoginTotpFailure`.
- Recovery code login success and failure are audited as `InteractiveLoginRecoveryCodeSuccess`/`InteractiveLoginRecoveryCodeFailure`.
- MFA enrollment/re-enrollment success and verification failures are audited as `MfaEnrollmentSuccess`/`MfaEnrollmentFailure`.
- Interactive sessions enforce a 15-minute idle timeout and a 60-minute absolute lifetime; persistent login and sliding expiration are disabled.
- Absolute session expiry is audited as `SessionTimeout`; idle expiry is audited as `IdleExpiry`, with only the safe user ID and expiry reason in metadata.

## Web / Admin UI Security

- Mandatory MFA for all interactive users (password + TOTP).
- **MFA freshness enforcement** for high-risk operations (token/key re-enable): the admin must have completed MFA verification within the last 5 minutes (`AuthConstants.HighRiskActionMfaFreshnessWindow`). Stale MFA sessions are rejected.
- Admin UI does **not** collect or handle the token PIN.
- Admin UI does **not** expose Jsign, PKCS#11 module path, or token configuration.
- Token re-enable requires MFA-authenticated admin with correct confirmation phrase.
- **Audit sanitization**: All `AuditEvent` records pass through `SensitiveDataSanitizer` at construction, stripping patterns matching API keys, passwords, token PINs, TOTP secrets, LDAP bind secrets, recovery/setup/reset codes, private keys, file contents, request bodies, and command-line secrets (`--storepass`). Sensitive field keys in audit dictionaries are also removed by `AuditEvent.SanitizeFields()`.

## Docker Compose Security Hardening

- Worker exposes **no public ports**.
- Web container **must not mount** PIN file, PKCS#11 module, or Jsign.
- `privileged: true` is **not the default** for any service. If required for token device access, it is documented as a last-resort option only.
- All services use least-privilege user where possible.

## Worker-Only Mounts

The following paths are mounted **only** on the worker container:

| Mount | Path (worker) | Purpose |
|-------|--------------|---------|
| PIN file | `/run/secrets/token_pin` | Token PIN (owner-readable only) |
| PKCS#11 middleware | `/usr/lib/pkcs11/` | Vendor HSM/token middleware |
| Trust certificates | `/etc/ssl/certs/sealforge/` | CA certificates for chain building |
| Artifact storage | `/var/lib/sealforge/artifacts` | Shared volume for input/output artifacts |

## TLS Private Key Boundary

**Only the reverse-proxy container (`reverse-proxy`) may access the TLS private key.** The TLS certificate and key files are mounted into Nginx via `./certs/:/etc/nginx/certs:ro`. No other container mounts any path from `./certs/`.

| Container | TLS key access | Mechanism |
|-----------|---------------|-----------|
| `reverse-proxy` | **Yes** — mounts `./certs/` ro, reads cert + key | Nginx reads from `/etc/nginx/certs/` |
| `sealforge-web` | **No** — never mounts certs/ | Receives only public metadata via HTTP headers |
| `sealforge-worker-jsign` | **No** — never mounts certs/ | No TLS key access at all |

The Web container receives **public-only** TLS metadata (mode, subject, issuer, validity, fingerprint, SAN match, self-signed flag) via `X-SealForge-Tls-*` proxy headers. These headers contain no secrets — the private key is never exposed in HTTP headers, environment variables, or configuration files.

### Certificate Replacement

When a TLS certificate is replaced:
1. The reverse-proxy container must be restarted to pick up the new cert (runtime copies under `/run/nginx-certs/` are not hot-applied).
2. `sealforge-web` must also be restarted. If only the reverse-proxy restarts with a new cert, the Web container detects the changed fingerprint and blocks signing jobs with a blocker message.
3. Both containers should be restarted together:
   ```bash
   docker compose restart reverse-proxy sealforge-web
   ```

## Client Trust

SealForge validates that the TLS certificate is internally consistent (cert + key match, valid dates, SAN matches public URL) but **cannot verify** that clients trust the issuing CA. For internal deployments with private/AD CS CAs, operators must deploy the issuing CA's root certificate to all client machines (browsers, CI/CD runners, API consumers).

## Web-Only Secret

The SecretProtector key (`sealforge_protector_key`) is mounted **only** on the web container:

| Mount | Path (web) | Purpose |
|-------|-----------|---------|
| SecretProtector key | `/run/secrets/sealforge_protector_key` | Protects DB-stored MFA/LDAP secrets |

This key is never accessible to the worker container, just as the token PIN is never accessible to the web container.

## Legal / Packaging

- Jsign is bundled in the worker image with version pinning and license notice.
- SafeNet/Thales PKCS#11 middleware is **not bundled**. Deployers provide it via mount.
- Microsoft SignTool is not included (Linux-only worker).
- `osslsigncode` is not included in V1.

## Related

- [Architecture](architecture.md)
- [Deployment Guide](deployment-docker-compose.md)
- [Operations Guide](operations.md)
