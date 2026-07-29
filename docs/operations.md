# SealForge Operations Guide

## Health Endpoints

SealForge exposes a public machine-readable dependency endpoint at `GET /health`.
It returns HTTP 200 for `Healthy` and `Degraded`, and HTTP 503 when the aggregate
status is `Unhealthy`. The JSON response contains the aggregate `status`, total
`duration` in milliseconds, and a `components` array. Each component entry has a
`name`, `status`, `duration`, `description`, and safe diagnostic `data`.

The `/health` components are:

- **postgresql** — Npgsql-backed PostgreSQL connectivity
- **worker** — active signing-job lease/heartbeat state
- **disk** — artifact storage and DataProtection key volume capacity
- **tls_certificate** — trusted proxy TLS metadata, fingerprint blocker, and expiry

Example probe:

```bash
curl -k https://localhost/health | jq
```

The Admin UI at `/admin/health` remains the operator-facing security warning page and reports:

- **Critical** — Token soft-lock, PIN secret missing, PKCS#11 module unavailable, Jsign unavailable, timestamp unavailable, verification unavailable, HTTPS misconfiguration, missing admin MFA setup
- **Warning** — NoOp scanner active, debug retention enabled, worker privileged, missing API client IP allowlist, long output retention, break-glass local admin
- **Info** — General system information

## Startup Checks

When starting the worker, verify:

1. **PIN file** is present at the configured path, owned by UID 1654 with mode 0400 (owner-read only).
2. **PKCS#11 module** is accessible at the configured path.
3. **Jsign executable** is available and runnable.
4. **Timestamp server** is reachable.
5. **PostgreSQL** is reachable and migrations are applied.

When starting the web container, verify:

1. **PostgreSQL** is reachable.
2. **Public URL** is correctly configured for HTTPS.
3. **Admin user** exists for first login.

## Logging

- Application logs are written to stdout/stderr (Docker-friendly).
- Audit events are stored in PostgreSQL `audit_events` (append-only).
- High-volume API/access events are stored in PostgreSQL `access_events` (append-only).
- Logs, audit events, and access events must not contain: API keys, passwords, setup codes, recovery codes, TOTP secrets, LDAP bind secrets, token PIN, private keys, artifact content, or full request bodies.
- Worker signing attempts, sign/timestamp/verify outcomes, token soft-lock, and jobs blocked by token/key state are recorded as `audit_events` with secret-free metadata.
- Admin password reset code generation, admin MFA reset, and artifact retention sweeps are recorded as `audit_events` with structured metadata.
- Interactive session absolute expiry and idle expiry are recorded as `SessionTimeout` and `IdleExpiry` audit events with safe metadata.
- Correlation via `jobId`, request id, and optional `clientCorrelationId`.
- Bootstrap exception: the initial setup code may be printed directly to container stdout once during first setup. It must not be written through `ILogger` or audit/access records.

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
| Worker logs "permission denied" | PIN file owner/permissions wrong | `sudo chown 1654:1654 secrets/token_pin && sudo chmod 0400 secrets/token_pin` |
| Health page shows critical token warning | Token soft-locked | Admin UI → Token Review |

## Monitoring

- **Health endpoint** — Poll `/health`; use `/admin/health` for operator-facing security warnings. The Admin dashboard's Hardware Token Status card reads the worker's internal `/api/v1/token-status` endpoint.
- **Worker logs** — `docker compose logs sealforge-worker-jsign -f`
- **Web logs** — `docker compose logs sealforge-web -f`
- **PostgreSQL** — Standard PostgreSQL monitoring practices
