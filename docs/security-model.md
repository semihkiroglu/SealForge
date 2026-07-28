# SealForge Security Model

## Overview

SealForge uses a **component-isolation** security model. Docker Compose service boundaries limit which component can reach signing secrets, cryptographic material, artifacts, state, and public traffic. These boundaries reduce blast radius; they are not a sandbox against a compromised Docker host or deployment administrator.

This document distinguishes security invariants from known implementation gaps. A control is not treated as effective merely because a domain type or UI exists.

## Threat Model

### Protected Assets

- PKCS#11 signing private keys and the token PIN
- TLS private key used by the reverse proxy
- SecretProtector key, DataProtection keys, protected MFA/LDAP data, password hashes, API-key hashes, recovery codes, and setup/reset material
- Input and signed artifacts, artifact hashes, signing assignments, and job state
- Audit/access records and PostgreSQL operational data

### Threat Actors and Entry Points

- Unauthenticated network clients targeting the reverse proxy, login/setup flows, and REST API
- Authenticated API clients that are allowed to submit files but may submit malformed or malicious artifacts
- Compromised Web or worker processes attempting to cross component boundaries
- Operators or attackers with write access to mounted PIN, middleware, trust, TLS, or artifact paths
- Credential-stuffing, API-key abuse, replay, resource-exhaustion, and artifact-tampering attempts

### Trust Assumptions and Limits

- The Docker host, Docker daemon, deployment configuration, image supply chain, and host administrators are trusted. Host-root or Docker-daemon compromise defeats container mount boundaries and is out of scope.
- The PKCS#11 token, its firmware, and deployer-supplied vendor middleware are trusted. SealForge does not protect against a malicious PKCS#11 module or a physically compromised token.
- Every CA certificate successfully imported from the worker trust mount is trusted by the worker. The base Compose host source is `${TRUST_DIR:-./trust}` and production Compose uses `./trust`; writers to the selected directory are therefore security administrators.
- V1 is a single-host, single-worker deployment. API and interactive-login rate limiters are in memory and reset when the Web process restarts.
- Artifact-volume and PostgreSQL encryption at rest are deployment responsibilities; SealForge does not provide transparent volume/database encryption.
- `NoOpScanner` is the default scanner and returns `Skipped`. It is not malware protection; authorized submitters must be trusted accordingly or a real scanner must be supplied.

## Security Boundaries

| Component | Can access | Must NOT access |
|-----------|-----------|----------------|
| `reverse-proxy` | Public HTTPS traffic and uploads in transit; TLS certificate/private key; public TLS metadata sent to Web | Token PIN, PKCS#11 module, Jsign, signing private keys, PostgreSQL credentials, worker-only trust files |
| `sealforge-web` | REST/Admin UI; PostgreSQL; SecretProtector key; DataProtection keys; public TLS metadata; shared artifact storage for upload, type detection, retention, and gated download | Token PIN, PKCS#11 module, Jsign, TLS private key, signing private keys |
| `sealforge-worker-jsign` | PostgreSQL queue/audit state; Jsign; PKCS#11 middleware; PIN file; worker trust store; shared artifact storage; signing key operations through the token | Public network ports, interactive session secrets, API-key creation, SecretProtector key, DataProtection keys, TLS private key |
| `postgres` | Jobs, leases, audit/access events, users, API clients, protected MFA/LDAP data, signing assignments, and runtime config | Raw PIN, TLS/signing private keys, SecretProtector/DataProtection keys, artifact bytes, plaintext passwords/API keys/MFA or LDAP secrets |

## PIN / Secret Protection

- The **raw token PIN must never** be stored in database, appsettings, environment-variable values, Web/API memory, Admin UI state, logs, audit records, or API responses.
- The canonical PIN path is a **read-only file mount** at `/run/secrets/token_pin`.
- In `docker-compose.yml`, `${SECRETS_DIR:-./secrets}/token_pin` is the host source and `PIN_FILE` configures the in-container `Worker:PinSecretFilePath`; `PIN_FILE` is a path, never the PIN value. The mount target remains `/run/secrets/token_pin`, so changing only `PIN_FILE` breaks path alignment. Production Compose uses the canonical paths directly.
- The recommended production mode is `0400`, owned by the worker runtime UID (currently 1654), with no group/other read permission.
- The Jsign command receives `--storepass file:<configured-path>` (normally `file:/run/secrets/token_pin`); the raw PIN is not included in process arguments.
- `Pkcs11KeyAccessProvider` rejects a missing, empty, or group/other-readable PIN file before it opens its preflight token session. Jsign still reads the same file directly for the signing subprocess, so host ownership and mode remain deployment controls as well.
- See [PIN File Guide](pin-file-guide.md) for creation, mount-path, and rotation details.

## Token / Key Protection

- Signing private keys remain in the PKCS#11 token; Jsign requests signing operations through deployer-supplied middleware.
- Base Compose maps `PKCS11_MODULE` and `WORKER_CERT_THUMBPRINT` to `Worker:Pkcs11ModulePath` and `Worker:CertificateThumbprint`; `PKCS11_DIR` selects the host directory mounted read-only at `/usr/lib/pkcs11/`.
- The current Jsign command passes `Worker:CertificateThumbprint` as its `--alias` argument.
- Before signing, `Pkcs11KeyAccessProvider` loads the configured module, opens an authenticated PKCS#11 session, and then disposes it. The worker uses single-threaded initialization because it processes one job at a time and some modules reject OS-locking initialization.
- `KeyAccessState` records a sanitized admin-review soft-lock and provides MFA-fresh re-enable UI with an exact confirmation phrase. An already locked state blocks the next job before artifact preparation or another token session.
- A failed preflight session soft-locks the key. After preflight, a Jsign failure classified by an explicit PKCS#11/session code, PIN or password authentication term, or provider identifier soft-locks immediately without reopening the token; an otherwise unclassified signing failure performs one session re-check and soft-locks only if that re-check fails. There is no automatic retry; an MFA-fresh admin re-enable is required.

## Artifact Signature Verification

- EXE, DLL, and MSI artifacts are verified with `osslsigncode verify`. The worker passes the rebuilt system CA bundle to both `-CAfile` (signer chain) and `-TSA-CAfile` (timestamp signer chain).
- Success requires a zero process exit status plus explicit successful signer-chain and timestamp verification output. Missing, failed, or bypassed timestamp verification fails closed; the worker never passes `-ignore-timestamp`.
- NUPKG artifacts are verified with `dotnet nuget verify --all <artifact.nupkg>`, which applies NuGet signature and trust validation using the worker system trust store.
- Verifier process output is not copied into audit records. Failures are sanitized before storage, and a job remains non-downloadable until signing, timestamping, and verification all succeed.

## Artifact Protection

- The Web service writes uploaded inputs and serves gated outputs; the worker reads inputs and writes signed outputs. Both components therefore require the same artifact storage, and artifact storage is **shared**, not a worker-only secret mount.
- Signed artifacts are **not downloadable** unless signing, timestamping, and verification all succeed.
- `SigningJob.MarkReadyForDownload` and `DownloadGate` fail closed unless the job reaches `ReadyForDownload` after all three stages.
- Verification/tool failure leaves the job non-downloadable; unverified output is never exposed through the download endpoint.
- Failed, cancelled, verify-failed, and partially processed artifacts are cleaned per retention policy.
- Artifact bytes remain readable to the Docker host and to each service with the shared volume mounted. Filesystem permissions, host encryption, backup handling, and volume isolation are deployment responsibilities.

## API Security

- No synchronous `sign-and-wait` endpoint.
- Status responses must not include `downloadAvailable` or `downloadUrl` convenience fields.
- API clients authenticate only through the Bearer scheme in the `Authorization` header; query-string and alternate-header API keys are not accepted.
- Raw API keys are shown only at creation time and stored as hashes. API clients never receive interactive-admin claims.
- Authentication checks key format/hash, enabled state, expiry, IP allowlist, and an in-memory per-client limit of 100 requests per 60 seconds.
- API key authentication success/failure, malformed or missing Bearer credentials, rate-limit rejection, and IP allowlist rejection are recorded as access events.
- V1 API endpoints declare and enforce the `submit`, `status`, or `download` scope required for the operation; an endpoint without scope metadata fails closed.
- `X-Forwarded-For` is processed only by ASP.NET Core's trusted-proxy middleware. The Web service trusts loopback and explicitly configured proxy addresses/networks only; direct Web exposure does not trust private-network headers.
- Only the reverse proxy should expose the Web service. Compose assigns the reverse proxy a fixed internal address and configures that address as the Web service's trusted proxy.

## Bootstrap and Database Restore

- `POST /api/setup/restore` is intentionally anonymous and has antiforgery disabled. It is available only while initial setup is required, but it does **not** require the one-time setup code in the current implementation.
- Treat the pre-setup period as a privileged bootstrap window: restrict network access, complete setup or restore immediately, and do not expose an uninitialized deployment to an untrusted network.
- The initial-setup restore path accepts a bounded PostgreSQL custom-format dump and runs `pg_restore`; successful restore marks setup complete. Error responses must contain sanitized output only.
- Authenticated `/admin/backup/download` and `/admin/restore` routes require the interactive-admin policy. Database dumps contain operational and protected credential state and must be stored, transported, and destroyed as sensitive backups.
- Restore operations enter maintenance mode and are audited, but the current admin restore route relies on the normal admin session policy rather than a separate five-minute MFA-freshness check.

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
- New interactive-login blocks are audited as `LoginRateLimitTriggered` without credential material. The manual-unlock audit gap is listed below.
- MFA enrollment/re-enrollment success and verification failures are audited as `MfaEnrollmentSuccess`/`MfaEnrollmentFailure`.
- PostgreSQL backup creation and restore start/success/failure are audited without dump content or raw subprocess output.
- Interactive sessions enforce a 15-minute idle timeout and a 60-minute absolute lifetime; persistent login and sliding expiration are disabled.
- Absolute session expiry is audited as `SessionTimeout`; idle expiry is audited as `IdleExpiry`, with only the safe user ID and expiry reason in metadata.
- Bootstrap exception: a newly generated initial setup code is printed once directly to container stdout and is not sent through `ILogger` or audit/access storage. Operators must treat bootstrap logs as sensitive and complete setup promptly.

## Web / Admin UI Security

- Mandatory MFA for all interactive users: password plus TOTP, with a one-time recovery-code fallback for eligible local users. LDAP recovery-code login is rejected in V1.
- **MFA freshness enforcement** for high-risk operations (token/key re-enable): the admin must have completed MFA verification within the last 5 minutes (`AuthConstants.HighRiskActionMfaFreshnessWindow`). Stale MFA sessions are rejected.
- Admin UI does **not** collect or handle the token PIN.
- Admin UI does **not** expose Jsign, PKCS#11 module path, or token configuration.
- Token re-enable requires MFA-authenticated admin with correct confirmation phrase.
- **Audit sanitization**: All `AuditEvent` records pass through `SensitiveDataSanitizer` at construction, stripping patterns matching API keys, passwords, token PINs, TOTP secrets, LDAP bind secrets, recovery/setup/reset codes, private keys, file contents, request bodies, and command-line secrets (`--storepass`). Sensitive field keys in audit dictionaries are also removed by `AuditEvent.SanitizeFields()`.

## Docker Compose Security Hardening

- `reverse-proxy` is the only service with a published host port.
- Worker exposes **no public ports**.
- `docker-compose.yml` places the worker behind the opt-in `worker` profile, while `docker-compose.prod.yml` starts it without a profile guard. Profile selection controls startup only; it is not a security boundary.
- Web container **must not mount** PIN file, PKCS#11 module, or Jsign.
- `privileged: true` is **not the default** for any service. If required for token device access, it is documented as a last-resort option only.
- The worker entrypoint starts as root to import CA certificates and normally resolves `APP_UID` before launching the long-running .NET worker as that non-root user. If `APP_UID` is absent or cannot be resolved, the current script warns and continues as root.
- Read-only bind mounts limit container writes, but they do not protect against a compromised host or Docker daemon.

## Worker-Only Mounts

The following paths are mounted **only** on the worker container. Host-source overrides were introduced in `docker-compose.yml`; production Compose uses the literal default sources shown below.

| Resource | Host source (`docker-compose.yml`) | Path (worker) | Purpose |
|----------|------------------------------------|---------------|---------|
| PIN file | `${SECRETS_DIR:-./secrets}/token_pin` | `/run/secrets/token_pin` | Token PIN (owner-readable only) |
| PKCS#11 middleware | `${PKCS11_DIR:-./pkcs11}` | `/usr/lib/pkcs11/` | Vendor HSM/token middleware |
| Trust certificates | `${TRUST_DIR:-./trust}` | `/etc/ssl/certs/sealforge/` | Operator-approved CA certificates imported at startup |

`PKCS11_MODULE` and `PIN_FILE` configure in-container file paths consumed by the worker; they do not change these bind-mount targets.

The trust mount accepts only reviewed CA material. See [Trust Store Guide](trust-store-guide.md) for `.crt` import behavior and artifact verification semantics.

## Shared Artifact Storage

Artifact storage crosses the Web/worker boundary by design:

| Component | Required access |
|-----------|-----------------|
| `sealforge-web` | Write uploaded inputs, inspect type, serve gated signed outputs, perform retention cleanup |
| `sealforge-worker-jsign` | Read queued inputs, sign in place, write final outputs, perform retention cleanup |

Both services must resolve artifact references against the same backing volume and compatible base path. The current Compose wiring gap is listed below; artifact storage must not be described as worker-only.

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

## Web-Only Secret and Key State

The production deployment keeps the following material on the Web side only:

| Mount | Path (web) | Purpose |
|-------|-----------|---------|
| SecretProtector key | `/run/secrets/sealforge_protector_key` | AES-256-GCM protection for DB-stored MFA/LDAP secret material |
| DataProtection key ring | `/var/lib/sealforge/dataprotection-keys` | ASP.NET Core cookie/DataProtection continuity across restarts |

Neither path is mounted into the worker. Losing or rotating these keys without a migration/recovery plan can invalidate cookies or make protected database values unreadable.

## Known Current Implementation Gaps

The following gaps were verified against the current V1 code and Compose files. They are not security guarantees and must be resolved before treating the deployment as production-ready:

1. **Artifact volume wiring:** Web code stores input artifacts and serves output artifacts, while worker code processes the same references. Both `docker-compose.yml` and `docker-compose.prod.yml` currently mount the artifact volume only into `sealforge-worker-jsign`; Web and worker therefore do not share the required backing storage. The non-production Compose file also leaves their base paths at different defaults (`/app/artifacts` for Web and `/var/lib/sealforge/artifacts` for worker).
2. **Development fallback keys:** The non-production Compose file does not mount `sealforge_protector_key` or a persistent DataProtection volume. If the protector key file is absent, `FileBasedSecretProtector` derives a development-only machine/user key instead of failing startup; this behavior is not acceptable for production.
3. **Trust-file suffix handling:** the worker entrypoint copies `.crt` and `.pem` files, but Debian `update-ca-certificates` activates only the copied `.crt` files. See [Trust Store Guide](trust-store-guide.md).
4. **Manual rate-limit unlock audit:** `POST /admin/rate-limits/unlock` mutates in-memory block state but currently does not publish the defined `LoginRateLimitUnlocked` audit event.

## Legal / Packaging

- Jsign is bundled in the worker image with version pinning and license notice.
- SafeNet/Thales PKCS#11 middleware is **not bundled**. Deployers provide it via mount.
- Microsoft SignTool is not included (Linux-only worker).
- `osslsigncode` and the .NET SDK are included for supported artifact verification; their third-party notices are retained in the image.

## Related

- [Architecture](architecture.md)
- [Deployment Guide](deployment-docker-compose.md)
- [Operations Guide](operations.md)
- [PIN File Guide](pin-file-guide.md)
- [Trust Store Guide](trust-store-guide.md)
