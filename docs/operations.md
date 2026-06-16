# SealForge Operations Guide

## Health Endpoint

SealForge provides a health/status endpoint through the Admin UI at `/admin/health` that reports:

- **Critical** — Token soft-lock, PIN secret missing, PKCS#11 module unavailable, Jsign unavailable, timestamp unavailable, verification unavailable, HTTPS misconfiguration, missing admin MFA setup
- **Warning** — NoOp scanner active, debug retention enabled, worker privileged, missing API client IP allowlist, long output retention, break-glass local admin
- **Info** — General system information

## Startup Checks

When starting the worker, verify:

1. **PIN file** is present at the configured path, owner-readable only (0600).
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
- Audit logs are stored in PostgreSQL (append-only).
- Logs must not contain: PIN, private keys, artifact content, or full request bodies.
- Correlation via `jobId` and optional `clientCorrelationId`.

## Backup

PostgreSQL database contains all operational state. Backup regularly:

```bash
docker compose exec postgres pg_dump -U postgres sealforge > sealforge-backup-$(date +%Y%m%d).sql
```

## Maintenance

### Apply Database Migrations

Migrations are applied automatically on first run via EF Core.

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
| Worker logs "permission denied" | PIN file permissions wrong | `chmod 0600 secrets/token_pin` |
| Health page shows critical token warning | Token soft-locked | Admin UI → Token Review |

## Monitoring

- **Health endpoint** — Poll `/admin/health` or check health page
- **Worker logs** — `docker compose logs sealforge-worker-jsign -f`
- **Web logs** — `docker compose logs sealforge-web -f`
- **PostgreSQL** — Standard PostgreSQL monitoring practices
