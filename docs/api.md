# SealForge API Reference

## Overview

SealForge exposes a REST API for submitting signing jobs, checking job status, and downloading signed artifacts.

**Base URL**: `https://your-sealforge-host/api/v1`  
**API Documentation**: Interactive Swagger UI available at `/swagger` when running in development mode.

## Authentication

All API requests require an API key sent via the `Authorization` header using the Bearer scheme:

```http
Authorization: Bearer <api-key>
```

API keys are managed through the Admin UI and authenticated via their hashed value. There is no X-Api-Key header support, fallback, or legacy compatibility path. Requests without a valid Bearer token receive a `401 Unauthorized` response.

**Important**: The API key is not the same as a user password. API keys are long-lived credentials intended for automated CI/CD clients. User passwords are used only for interactive Admin UI login, which also requires TOTP MFA.

## API Flow

```
POST /signing-jobs          → Submit artifact for signing
GET  /signing-jobs/{jobId}  → Check job status
GET  /signing-jobs/{jobId}/download → Download signed artifact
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
  "jobId": "abc123def456...",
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

**curl**:
```bash
curl -s https://sealforge.example.com/api/v1/signing-jobs/abc123def456... \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}" | jq .
```

**PowerShell**:
```powershell
$headers = @{ Authorization = "Bearer $env:SEALFORGE_API_KEY" }
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs/abc123def456..." `
  -Headers $headers
```

**Response** `200 OK`:
```json
{
  "jobId": "abc123def456...",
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
  "jobId": "abc123def456...",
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
  "jobId": "abc123def456...",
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

Only available when status is `ReadyForDownload`. Other statuses return `403 Forbidden`.

```http
GET /api/v1/signing-jobs/{jobId}/download
```

**curl**:
```bash
curl -o my-app-signed.exe \
  https://sealforge.example.com/api/v1/signing-jobs/abc123def456.../download \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}"
```

**PowerShell**:
```powershell
$headers = @{ Authorization = "Bearer $env:SEALFORGE_API_KEY" }
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs/abc123def456.../download" `
  -Headers $headers `
  -OutFile "my-app-signed.exe"
```

**Response** `200 OK` with `application/octet-stream` binary content.

**Response** `403 Forbidden` when status is not `ReadyForDownload`:
```json
{
  "type": "https://tools.ietf.org/html/rfc7235",
  "title": "Forbidden",
  "status": 403
}
```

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
| `507 Insufficient Storage` | Storage volume does not have enough capacity to process this artifact |

All error responses (except `403 Forbidden` on the download endpoint, which returns `ProblemDetails`) follow a consistent JSON format:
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
