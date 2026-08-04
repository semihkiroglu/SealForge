# SealForge API Reference

## Overview

SealForge exposes a REST API for submitting signing jobs, checking job status, downloading signed artifacts, and administering the system.

**Base URL**: `https://your-sealforge-host/api/v1`
**Swagger UI**: Available at `/swagger` when running in development mode.

## Authentication

### API Key (Bearer Token)

All `/api/v1/*` requests require an API key sent via the `Authorization` header using the Bearer scheme:

```http
Authorization: Bearer ***
```

API keys are managed through the Admin UI and authenticated via their hashed value. There is no `X-Api-Key` header support, fallback, or legacy compatibility path. Requests without a valid Bearer token receive a `401 Unauthorized` response.

**Important**: The API key is not the same as a user password. API keys are long-lived credentials intended for automated CI/CD clients. User passwords are used only for interactive Admin UI login, which also requires TOTP MFA.

### Interactive Session (Cookie)

Admin endpoints use cookie-based authentication established through the Blazor Admin UI login flow. These endpoints require an active interactive session with MFA and the `Admin` role.

## API Flow

```
POST /api/v1/signing-jobs          → Submit artifact for signing
GET  /api/v1/signing-jobs/{jobId}  → Check job status
GET  /api/v1/signing-jobs/{jobId}/download → Download signed artifact
```

There is **no synchronous endpoint**. Clients must poll status after submission.

## Job Statuses

| Status | Description |
|--------|-------------|
| `Created` | Job received, not yet queued |
| `Queued` | Job added to processing queue |
| `Processing` | Worker has claimed the job |
| `ReadyForDownload` | Signing, timestamping, and verification succeeded |
| `Failed` | Signing, timestamping, or verification failed |
| `Cancelled` | Job cancelled by admin |
| `Expired` | Output TTL expired before download |
| `BlockedByTokenState` | Token soft-locked; admin review required |

## Submit Signing Job

Submit an artifact for signing via multipart form.

**Important**: `artifactType` is not a client-supplied field. The server detects and validates the artifact type from the file extension and content structure. Supported types are `.exe`, `.dll`, `.msi`, and `.nupkg`. Unsupported extensions return `415 Unsupported Artifact Type`. Extension/content mismatches (e.g., `.msi` containing PE executable content) return `400 Invalid Artifact`.

```http
POST /api/v1/signing-jobs
Content-Type: multipart/form-data

--boundary
Content-Disposition: form-data; name="artifact"; filename="my-app.exe"
Content-Type: application/octet-stream

[binary data]
--boundary
Content-Disposition: form-data; name="clientCorrelationId"
Content-Type: text/plain

build-123
--boundary--
```

**curl**:
```bash
curl -X POST https://sealforge.example.com/api/v1/signing-jobs \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}" \
  -F "artifact=@my-app.exe" \
  -F "clientCorrelationId=build-123"
```

**PowerShell**:
```powershell
$headers = @{
    Authorization = "Bearer $env:SEALFORGE_API_KEY"
}
$form = @{
    artifact = Get-Item -Path ".\my-app.exe"
    clientCorrelationId = "build-123"
}
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs" `
  -Method Post `
  -Headers $headers `
  -Form $form
```

**Response** `201 Created`:
```json
{
  "jobId": "a1b2c3d4e5f6...",
  "status": "Created",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": null,
  "failureReason": null
}
```

## Check Job Status

```http
GET /api/v1/signing-jobs/{jobId}
```

The `jobId` is a GUID (e.g. `a1b2c3d4-e5f6-7890-abcd-ef1234567890`).

**curl**:
```bash
curl -s https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890 \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}" | jq .
```

**PowerShell**:
```powershell
$headers = @{ Authorization = "Bearer $env:SEALFORGE_API_KEY" }
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890" `
  -Headers $headers
```

**Response** `200 OK`:
```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "Queued",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": null,
  "failureReason": null
}
```

**Response** when `ReadyForDownload`:
```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "ReadyForDownload",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": "2026-06-15T10:30:45Z",
  "failureReason": null
}
```

**Response** when `Failed`:
```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "Failed",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": "2026-06-15T10:30:10Z",
  "failureReason": "Verification failed: signature does not match"
}
```

**Response** `404 Not Found`:
```json
{
  "error": "Signing job not found."
}
```

## Download Signed Artifact

Only available when status is `ReadyForDownload`. Other statuses return `403 Forbidden` (empty body).

```http
GET /api/v1/signing-jobs/{jobId}/download
```

**curl**:
```bash
curl -o my-app-signed.exe \
  https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890/download \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}"
```

**PowerShell**:
```powershell
$headers = @{ Authorization = "Bearer $env:SEALFORGE_API_KEY" }
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890/download" `
  -Headers $headers `
  -OutFile "my-app-signed.exe"
```

**Response** `200 OK` with `application/octet-stream` binary content.

**Response** `403 Forbidden` when status is not `ReadyForDownload` — returns an empty body (ASP.NET Core default Forbid result).

**Response** `404 Not Found` when the job does not exist or the output artifact is not available.

## Health Endpoint

The health check endpoint returns the latest snapshot from a **background health collection service** that runs every 30 seconds. It does **not** run a live health check per request; snapshot staleness is at most ~30 seconds.

The endpoint operates in two modes depending on authentication. It does **not** return `401 Unauthorized` or `403 Forbidden` — unauthenticated callers always receive a valid response.

### Purpose

- **Docker / orchestrator liveness probes** — call without authentication for a minimal status check that includes `checkedAt`.
- **Operational dashboards** — call with an API key that has the `health:read` scope to get a full component-level breakdown with `checkedAt`.

### Request

```http
GET /health
```

### Mode 1 — Anonymous / Unauthenticated (Minimal)

No authentication required. Returns `status` and `checkedAt` (ISO 8601 UTC timestamp of when the background service collected this data). Cookie-based interactive sessions (logged-in admin browser) also receive the minimal response — the endpoint only inspects the `Authorization: *** header.

**curl**:
```bash
curl https://sealforge.example.com/health
```

**Response** `200 OK`:
```json
{"status":"Healthy","checkedAt":"2026-06-15T10:30:00.0000000+00:00"}
```

Possible values for `status` are `Healthy`, `Degraded`, and `Unhealthy`. The `checkedAt` value is the UTC timestamp of the most recent background health collection (at most ~30 seconds old).

### Mode 2 — Authenticated (Detailed)

When the request includes a valid `Authorization: Bearer *** header and the key holds the `health:read` scope, the endpoint returns a full component breakdown with `checkedAt`.

**curl**:
```bash
curl -H "Authorization: Bearer ${SEAL...KEY}" https://sealforge.example.com/health
```

**Response** `200 OK`:
```json
{
  "status": "Healthy",
  "duration": 15.345,
  "components": [
    {
      "name": "disk-space",
      "status": "Healthy",
      "duration": 0.105,
      "description": "Sufficient space available on artifact disk.",
      "data": {
        "thresholdPercentage": 90.0,
        "volumes": {
          "artifactStorage": {
            "path": "/var/lib/sealforge/artifacts",
            "totalBytes": 107374182400,
            "availableBytes": 64424509440,
            "usedPercentage": 40.0
          }
        }
      }
    },
    {
      "name": "postgres",
      "status": "Healthy",
      "duration": 8.2,
      "description": "PostgreSQL connection is healthy.",
      "data": {
        "provider": "Npgsql",
        "pgdataVolume": {
          "path": "/var/lib/postgresql/data",
          "totalBytes": 53687091200,
          "availableBytes": 34913288192,
          "usedPercentage": 35.0
        }
      }
    },
    {
      "name": "tls_certificate",
      "status": "Healthy",
      "duration": 0.001,
      "description": "TLS certificate is healthy.",
      "data": {
        "observed": true,
        "fingerprintChanged": false,
        "expiryWarning": false,
        "notAfter": "2027-03-15T12:00:00Z",
        "mode": "Production"
      }
    },
    {
      "name": "token-health",
      "status": "Healthy",
      "duration": 250.0,
      "description": "All token health checks passed.",
      "data": {
        "workerStatusApiUrl": "http://sealforge-worker-jsign:8081/",
        "tokenStatus": "Detected",
        "moduleConfigured": true,
        "moduleAvailable": true,
        "configurationComplete": true,
        "tokenDetected": true,
        "tokenLabel": "Example EV Code Signing Token",
        "tokenSerialNumber": "0123456789ABCDEF",
        "pinConfigured": true,
        "toolsReady": true,
        "timestampReachable": true,
        "timestampUrl": "http://timestamp.digicert.com",
        "lockedInstanceCount": 0,
        "signingCertificateValid": "true",
        "signingCertificateNotAfter": "2027-03-15T12:00:00Z",
        "signingCertificateDaysRemaining": "225",
        "signingCertificateThumbprintMatch": "true",
        "jsignAvailable": true,
        "verificationAvailable": true
      }
    },
    {
      "name": "worker",
      "status": "Healthy",
      "duration": 15.0,
      "description": "Worker is running with active leases.",
      "data": {
        "activeLeases": 1,
        "staleLeases": 0,
        "lastHeartbeat": "2026-06-15T10:29:55.0000000+00:00"
      }
    }
  ],
  "checkedAt": "2026-06-15T10:30:00.0000000+00:00"
}
```

#### Fields (detailed response — Mode 2 only)

All fields in the table below are returned **only** in authenticated (Mode 2) responses. The anonymous (Mode 1) response contains only `status` and `checkedAt`.

| Field | Type | Description |
|-------|------|-------------|
| `status` | string | Aggregate health: `Healthy`, `Degraded`, or `Unhealthy` |
| `duration` | number | Total check duration in milliseconds |
| `components` | array | Per-component health entries |
| `components[].name` | string | Component key (`disk-space`, `postgres`, `tls_certificate`, `token-health`, `worker`) |
| `components[].status` | string | Component health: `Healthy`, `Degraded`, or `Unhealthy` |
| `components[].duration` | number | Component check duration in milliseconds |
| `components[].description` | string | Human-readable component health description |
| `components[].data` | object | Per-component data dictionary — content varies by component and configuration |
| `components[].data.volumes` | object | **disk-space** only — map of volume name to volume info (path, totalBytes, availableBytes, usedPercentage) |
| `components[].data.thresholdPercentage` | number | **disk-space** only — usage percentage that triggers Degraded status |
| `components[].data.provider` | string | **postgres** only — connection provider (`"Npgsql"`) |
| `components[].data.pgdataVolume` | object | **postgres** only — present only when `HealthChecks__PgDataPath` is configured. Fields: `path`, `totalBytes`, `availableBytes`, `usedPercentage`. When not configured, the postgres `data` object contains only `provider`. |
| `components[].data.observed` | bool | **tls_certificate** only — whether TLS certificate metadata has been observed via a trusted proxy request |
| `components[].data.fingerprintChanged` | bool | **tls_certificate** only — true if the TLS certificate fingerprint has changed |
| `components[].data.expiryWarning` | bool | **tls_certificate** only — true if the certificate will expire within 30 days |
| `components[].data.notAfter` | string | **tls_certificate** only — certificate expiry date (ISO 8601) |
| `components[].data.mode` | string | **tls_certificate** only — TLS operation mode |
| `components[].data.tokenStatus` | string | **token-health** only — hardware token state (`Detected`, `NotDetected`, `NotConfigured`, `Unavailable`) |
| `components[].data.moduleConfigured` | bool | **token-health** only — whether the PKCS#11 module path is configured |
| `components[].data.moduleAvailable` | bool | **token-health** only — whether the PKCS#11 module is accessible on disk |
| `components[].data.configurationComplete` | bool | **token-health** only — whether all required token configuration is present |
| `components[].data.tokenDetected` | bool | **token-health** only — whether a hardware token was detected |
| `components[].data.tokenLabel` | string | **token-health** only — human-readable token label |
| `components[].data.tokenSerialNumber` | string | **token-health** only — token serial number |
| `components[].data.pinConfigured` | bool | **token-health** only — whether the token PIN has been configured |
| `components[].data.toolsReady` | bool | **token-health** only — whether signing and verification tools are available |
| `components[].data.timestampReachable` | bool | **token-health** only — whether the timestamp authority is reachable |
| `components[].data.timestampUrl` | string | **token-health** only — configured timestamp authority URL |
| `components[].data.lockedInstanceCount` | number | **token-health** only — number of locked key access instances |
| `components[].data.signingCertificateValid` | string | **token-health** only — whether the signing certificate is valid (`"true"` or `"false"`) |
| `components[].data.signingCertificateNotAfter` | string | **token-health** only — signing certificate expiry date |
| `components[].data.signingCertificateDaysRemaining` | string | **token-health** only — days until certificate expires |
| `components[].data.signingCertificateThumbprintMatch` | string | **token-health** only — whether the certificate thumbprint matches the configured value |
| `components[].data.jsignAvailable` | bool | **token-health** only — whether the Jsign tool is available |
| `components[].data.verificationAvailable` | bool | **token-health** only — whether the verification tool is available |
| `components[].data.activeLeases` | number | **worker** only — number of actively leased signing jobs |
| `components[].data.staleLeases` | number | **worker** only — number of expired leases (indicates unresponsive worker) |
| `components[].data.lastHeartbeat` | string | **worker** only — timestamp of most recent worker lease (ISO 8601, empty string when no lease exists) |
| `checkedAt` | string | ISO 8601 UTC timestamp of when the background service collected this snapshot (at most ~30 seconds old) |

### HTTP Status Semantics

The HTTP status code is set by ASP.NET Core's default health-check middleware **before** the custom ResponseWriter runs:

- `200 OK` — aggregate status is `Healthy` or `Degraded`
- `503 Service Unavailable` — aggregate status is `Unhealthy`

A `Degraded` component does not change the HTTP status — the endpoint still returns `200`.

### Background Collection

Health data is collected every **30 seconds** by a background service (`HealthSnapshotService`) and cached in memory. All requests to `/health` and the Admin Health page read from this cache. A manual **Refresh** on the Admin Health page forces an immediate re-check and cache update.

### Error Responses

Rate-limited API keys receive `429 Too Many Requests` with `{"error":"Rate limit exceeded"}`. No other error responses are returned — the endpoint never produces `401` or `403`.

The response also includes `Cache-Control: no-store`.

### DB-Down Behavior

When the PostgreSQL database is unreachable, the aggregate health status is `Unhealthy` and the endpoint returns HTTP `503 Service Unavailable`. The `/health` endpoint itself remains available — it is exempt from the `DatabaseUnavailableMiddleware` redirect that applies to interactive UI paths.

API clients calling `/api/*` endpoints are **not** redirected to `/database-unavailable`. When the database is down, API endpoints return their own structured error responses (e.g., the restore endpoint returns `503 Service Unavailable` with `{"error":"..."}`).

The health endpoint's background snapshot service may briefly return stale data until the next collection cycle (up to 30 seconds) when the database becomes unreachable or recovers. After recovery, the snapshot updates automatically.

## Admin Endpoints

Admin endpoints require an interactive session with MFA and the `Admin` role. They are not part of the `/api/v1` group and do not use API key authentication.

The following are **Blazor Server pages** (HTML UI, not JSON APIs):

| Page | Route | Purpose |
|------|-------|---------|
| Admin Tokens | `/admin/tokens` | Token inventory + Add Token wizard (V2-001): Connect → Detect → Select → PIN → Verify & Save; runtime_config token selection and `token.pin_persist` toggle (TOKENCFG-002 / PIN-002) |
| Token Review | `/admin/token-review` | Encrypted PIN entry (WebCrypto → worker RSA → encrypted blob), key re-enable after soft-lock (PIN-001) |
| Admin Settings | `/admin/settings` | Runtime configuration: Retention & Session Security thresholds with recommended defaults (SETTINGS-001) |
| Health | `/admin/health` | Health snapshot + security warnings (30s background refresh) |
| Users / API Clients / Jobs / Audit / LDAP Realms / Signing Assignments / Backup / Rate Limits | `/admin/*` | Standard administration pages |

### Audit Log Export

```http
GET /admin/audit/export?startDate=...&endDate=...&format=...&eventType=...&outcome=...&limit=...&offset=...
```

Query parameters:

| Parameter | Required | Description |
|-----------|----------|-------------|
| `startDate` | No | Start date (ISO 8601). Legacy `from` is also accepted. |
| `endDate` | No | End date (ISO 8601). Legacy `to` is also accepted. |
| `format` | No | Output format: `json` (default) or `csv` |
| `eventType` | No | Filter by event type |
| `outcome` | No | Filter by outcome |
| `limit` | No | Max records to return (capped by server) |
| `offset` | No | Record offset for pagination |

### PostgreSQL Backup Download

```http
GET /admin/backup/download
```

Creates a temporary PostgreSQL custom-format dump and streams it directly to the admin browser. Returns `200 OK` with `application/octet-stream` content.

Possible error responses: `504 Gateway Timeout` (backup timed out), `503 Service Unavailable` (backup failed).

### PostgreSQL Restore

```http
POST /admin/restore
Content-Type: multipart/form-data
```

Upload a PostgreSQL custom-format `.dump` file to restore. Puts the application into maintenance mode during the restore.

Possible responses: `200 OK` (success), `400 Bad Request` (invalid file), `409 Conflict` (maintenance op already in progress), `413 Payload Too Large` (file exceeds max restore size), `422 Unprocessable Entity` (restore failed), `504 Gateway Timeout` (restore timed out).

### List Rate Limits

```http
GET /admin/rate-limits
```

Returns a list of all blocked IPs and usernames with their lock expiry and failure counts.

### Unlock Rate Limit

```http
POST /admin/rate-limits/unlock
Content-Type: application/json

{
  "type": "ip",
  "value": "192.168.1.100"
}
```

Manually unlocks a blocked IP or username.

## Initial Setup Restore

During initial setup (before the first admin is configured), a public endpoint is available to restore a PostgreSQL backup. No authentication required.

```http
POST /api/setup/restore
Content-Type: multipart/form-data
```

Form field: `file` or `backup` (the `.dump` restore file).

Returns `200 OK` on success, `400 Bad Request` for invalid files, `409 Conflict` if setup is already complete or a restore is in progress, `503 Service Unavailable` if the database is unreachable, or `504 Gateway Timeout` if the restore exceeds the timeout.

## Error Responses

| HTTP Status | Meaning |
|-------------|---------|
| `400 Bad Request` | Missing or invalid fields, or extension/content mismatch |
| `403 Forbidden` | Artifact not yet ready for download, or access denied |
| `404 Not Found` | Job ID does not exist |
| `409 Conflict` | Job state conflict (e.g., already completed) |
| `413 Payload Too Large` | Artifact exceeds the configured maximum upload size (`SEALFORGE_MAX_UPLOAD_SIZE`, default 1024 MiB) |
| `415 Unsupported Artifact Type` | File extension is not supported (.exe, .dll, .msi, .nupkg only) |
| `500 Internal Server Error` | Unexpected server error |
| `503 Service Unavailable` | TLS fingerprint blocker active, or temporary service issue |
| `507 Insufficient Storage` | Storage volume does not have enough capacity to process this artifact |

All error responses (except `403 Forbidden` on the download endpoint) follow a consistent JSON format:
```json
{
  "error": "Human-readable error message"
}
```

## Generic CI Integration Snippet

```yaml
# Generic CI pipeline step — adapt to your CI system
steps:
  - name: Submit signing job
    run: |
      RESPONSE=$(curl -X POST "${SEALFORGE_URL}/api/v1/signing-jobs" \
        -H "Authorization: Bearer ${SEALFORGE_API_KEY}" \
        -F "artifact=@${ARTIFACT_PATH}" \
        -F "clientCorrelationId=${CI_PIPELINE_ID}")
      JOB_ID=$(echo "$RESPONSE" | jq -r '.jobId')

  - name: Wait for signing
    run: |
      # Poll until ReadyForDownload or Failed
      while true; do
        STATUS=$(curl -s "${SEALFORGE_URL}/api/v1/signing-jobs/${JOB_ID}" \
          -H "Authorization: Bearer ${SEALFORGE_API_KEY}" | jq -r '.status')
        case "$STATUS" in
          ReadyForDownload) break ;;
          Failed) exit 1 ;;
          *) sleep 5 ;;
        esac
      done

  - name: Download signed artifact
    run: |
      curl -o "${ARTIFACT_PATH}.signed" \
        "${SEALFORGE_URL}/api/v1/signing-jobs/${JOB_ID}/download" \
        -H "Authorization: Bearer ${SEALFORGE_API_KEY}"
```

> **Note**: The above snippet is generic. Jenkins, GitLab CI, TeamCity, and other systems each have their own syntax for variables, secrets, and conditionals. Consult your CI system's documentation to adapt it.

## Polling and Backoff Guidance

Because SealForge does **not** provide a synchronous submit-and-poll endpoint, clients **must** poll for job completion. Follow these guidelines to reduce server load and handle transient errors.

### Recommended Delay Between Polls

| Job Age | Poll Interval | Rationale |
|---------|--------------|-----------|
| 0–30 seconds | Every 5 seconds | Typical signing jobs complete quickly |
| 30–120 seconds | Every 10 seconds | Extended processing (large artifacts, slow tokens) |
| > 120 seconds | Every 20 seconds | Unlikely for V1; avoids unnecessary load |

### Exponential Backoff on HTTP Errors

If a poll returns a non-2xx status (network error, 429 Too Many Requests, 503 Service Unavailable), apply exponential backoff:

```
Wait 2s → 4s → 8s → 16s → max 30s
```

After 5 consecutive errors, fail the job and alert operations.

### Idempotency

All status queries are idempotent and safe to repeat. Use the `jobId` returned at submission for all subsequent polls.

### Timeout

If a job has not reached a terminal status (`ReadyForDownload`, `Failed`, `Cancelled`, `Expired`, `BlockedByTokenState`) within **30 minutes**, consider it stalled and contact operations.

### Terminal Statuses to Stop Polling

Stop polling when the status is any of:
- `ReadyForDownload` — proceed to download
- `Failed` — inspect `failureReason` and retry by submitting a new job
- `Cancelled` — job was cancelled by an admin
- `Expired` — output TTL expired before download
- `BlockedByTokenState` — token soft-locked; contact admin
