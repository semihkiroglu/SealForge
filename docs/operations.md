# SealForge Operations Guide

## Health Endpoints

### Public Health Endpoint (`GET /health`)

SealForge exposes a health endpoint at `GET /health` backed by a **background snapshot**
service that collects health data every 30 seconds. Requests do not trigger live checks
— they read from the in-memory cache.

The endpoint operates in two modes:

- **Anonymous / unauthenticated** — returns `{"status":"Healthy","checkedAt":"..."}`.
  Suitable for Docker HEALTHCHECK and orchestrator liveness probes.
- **Authenticated via Bearer token** — when the API key holds `health:read` scope,
  returns the full component breakdown with `status`, `duration`, `components[]`, and
  `checkedAt`.

HTTP status: 200 for `Healthy`/`Degraded`, 503 for `Unhealthy`. Never returns 401/403
— unauthenticated callers always receive the minimal response.

```bash
# Minimal (anonymous)
curl -k https://localhost/health

# Detailed (authenticated)
curl -k https://localhost/health -H "Authorization: Bearer <api-key>"
```

### Admin Health Warnings UI (`/admin/health`)

The Admin UI at `/admin/health` displays the latest health snapshot (refreshed in the
background every 30 seconds) and security warnings. The page auto-refreshes every 30
seconds without user interaction; a **Refresh** button forces an immediate re-check.

Warnings reported:

- **Critical** — Token soft-lock, PIN secret missing, PKCS#11 module unavailable, Jsign unavailable, timestamp unavailable, verification unavailable, HTTPS misconfiguration, missing admin MFA setup
- **Warning** — NoOp scanner active, debug retention enabled, unexpected worker privilege/hardening drift, missing API client IP allowlist, long output retention, break-glass local admin
- **Info** — General system information

## Startup Checks

When starting the worker, verify:

1. **PIN availability** — production: the encrypted PIN blob exists in the `pin-store` volume (or the admin enters the PIN via Admin → Token Review); local dev with the legacy fallback: the PIN file is present at the configured path, owned by UID 1654 with mode 0400 (owner-read only).
2. **PKCS#11 module** is accessible at the configured path.
3. **Jsign executable** is available and runnable.
4. **Timestamp server** is reachable.
5. **PostgreSQL** is reachable and migrations are applied.
6. **USB deployments only:** `sealforge-pcscd` is healthy, the worker can see `/run/pcscd/pcscd.comm`, and the PIN-free USB smoke test passes.

The CA importer is fail-closed. If any trust input is rejected,
`sealforge-worker-ca-init` exits non-zero and the worker remains blocked on its
`service_completed_successfully` dependency while web/nginx/postgres may still
be running. Diagnose and recover with the same Compose file list used by the
deployment:

```bash
docker compose ps --all
docker compose logs sealforge-worker-ca-init
# Correct trust/ input, then:
docker compose up --no-deps sealforge-worker-ca-init
docker compose up -d sealforge-worker-jsign
```

Do not treat a healthy public `/health` response alone as proof that physical
token signing is available.

When starting the web container, verify:

1. **PostgreSQL** is reachable.
2. **Public URL** is correctly configured for HTTPS.
3. **Admin user** exists for first login.

## Logging

SealForge uses three independent logging layers with distinct purposes:

### 1. ILogger → stdout (Docker diagnostic)

Application logs are written as one structured JSON object per line to
stdout/stderr via `SealForgeJsonConsoleFormatter`. Each line contains:
`timestamp`, `level`, `correlationId`, `sourceContext`, `message`, and
`exception` (when present).

**Per-request logging policy:**
- Application routes (`/login`, `/setup`, `/admin/*`, `/api/*`, etc.) → `Information`
- Diagnostic-noise paths (static assets, Blazor framework, health, favicon) → `Debug`
- Noise paths: `/_framework/*`, `/_content/*`, `/_blazor/*`, `/health`,
  `/app.js`, `/app.css`, `/favicon*`

Requests to noise paths are invisible in normal `docker logs` output.
Set `Logging:LogLevel:Default=Debug` in `appsettings.Development.json` to
make them visible during development.

**Secrets policy:** stdout must not contain API keys, passwords, setup codes,
recovery codes, TOTP secrets, LDAP bind secrets, token PIN, private keys,
artifact content, or full request bodies.

**Bootstrap exception:** the initial setup code is printed once directly to
container stdout via `Console.WriteLine`, not through `ILogger`. It must not
be written through `ILogger` or audit/access records.

**Getting the initial setup code:**
```bash
docker logs sealforge-web 2>&1 | grep "setup code"
```

### 2. IAuditService → PostgreSQL `audit_events` (security audit)

Security audit events are stored in PostgreSQL `audit_events` (append-only).
Covers: login success/failure, MFA events, admin actions, signing pipeline
lifecycle, retention sweeps, rate-limit triggers, session expiry.
~35 event types defined in `AuditEventTypes`. All metadata is sanitized
through `SensitiveDataSanitizer` before persistence.

### 3. IAuditService → PostgreSQL `access_events` (API access)

High-volume API/access activity is stored separately in PostgreSQL
`access_events` (append-only). Includes endpoint, method, status code,
source IP, request id, API client id (when authenticated), job id, and
client correlation id when available. Same sanitization contract as audit.

## Backup

PostgreSQL database contains all operational state. Backup regularly:

```bash
docker compose exec postgres pg_dump -U postgres sealforge > sealforge-backup-$(date +%Y%m%d).sql
```

## Maintenance

### Apply Database Migrations

Migrations are applied automatically on first run via EF Core.

### Admin Recovery

If an admin loses access to their account (e.g. forgotten password, locked out due to MFA loss), a one-time recovery code can be generated at the host/container level without the web server running:

```bash
# Inside the sealforge-web container:
dotnet SealForge.Web.dll recover-admin --user admin@example.com
```

If exactly one enabled local admin exists, `--user` can be omitted:

```bash
dotnet SealForge.Web.dll recover-admin
```

If multiple local admins exist, the command lists them and requires `--user` to specify which one.

What the command does:
1. Generates a high-entropy, single-use, short-lived (30 min) password reset code.
2. Prints the plaintext code only to the explicit operator command stdout (only shown once).
3. Does not write the plaintext code through `ILogger`, audit events, access events, or the database.
4. Marks MFA reset required — the admin must re-enroll MFA after password reset.
5. Deletes all unused recovery codes for that admin.
6. Rotates the security stamp, invalidating any existing sessions.
7. Creates an audit event with secret-free metadata only.

The admin then uses the code at the password reset page to set a new password and re-enroll MFA.

**Security notes:**
- The plaintext code is only displayed once and is never stored in the database, audit events, access events, or normal application logs.
- Only a cryptographic hash of the code is persisted (using ASP.NET Core PasswordHasher).
- The code expires after 30 minutes.
- MFA reset ensures the admin must re-establish MFA enrollment.
- Unused recovery codes are purged to prevent backdoor access.

### Clean Up Old Artifacts

Artifact cleanup follows retention policy:
- Output after first download: 30 minutes TTL
- Output never downloaded: 24 hours TTL
- Debug failed artifacts: 120 minutes (disabled by default)

### Update Worker (Jsign)

Worker image bundles Jsign. To update Jsign, rebuild the worker image:

```bash
docker compose build sealforge-worker-jsign
docker compose up -d sealforge-worker-jsign
```

## Troubleshooting

| Symptom | Possible Cause | Check |
|---------|---------------|-------|
| Job stays `Queued` | Worker not running | `docker compose ps` |
| Job fails immediately | PIN/PKCS#11 module missing | Worker logs |
| `403` on download | Job not yet `ReadyForDownload` | Check job status |
| Worker logs "permission denied" | PIN file owner/permissions wrong (legacy dev fallback only) | `sudo chown 1654:1654 secrets/token_pin && sudo chmod 0400 secrets/token_pin` |
| Health page shows critical token warning | Token soft-locked | Admin UI → Token Review |

## Monitoring

- **Health endpoint** — Poll `/health` (minimal); use `/admin/api/health` (authenticated) for detailed component health. The Admin dashboard's Hardware Token Status card reads the worker's internal `/api/v1/token-status` endpoint.
- **Worker logs** — `docker compose logs sealforge-worker-jsign -f`
- **Web logs** — `docker compose logs sealforge-web -f`
- **PostgreSQL** — Standard PostgreSQL monitoring practices
