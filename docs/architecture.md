# SealForge Architecture

## System Overview

SealForge uses a layered .NET codebase deployed as seven Docker Compose services. `nginx` is the only public entry point. Web and worker share PostgreSQL state and are designed to share artifact storage, while signing material remains worker-only.

```
                              Public HTTPS
                                    │
                          ┌─────────▼──────────┐
                          │        nginx        │
                          │ TLS / Web routing   │
                          └─────────┬──────────┘
                                    │ HTTP :8080
                          ┌─────────▼──────────┐
                          │   sealforge-web    │
                          │ REST / Admin / Auth│
                          └──────┬───────┬─────┘
                                 │       │
                    jobs / state │       │ uploads / downloads
                                 │       │
                        ┌────────▼───┐ ┌─▼───────────────────┐
                        │  postgres  │ │ artifact filesystem │
                        └────────▲───┘ └─▲───────────────────┘
                                 │       │
                    queue / lease│       │ inputs / outputs
                                 │       │
                          ┌──────┴───────┴───────┐
                          │sealforge-worker-jsign│
                          │  Jsign / PKCS#11     │
                          └──────────────────────┘
        sealforge-worker-ca-init (one-shot trust import, no network)
        sealforge-secret-init   (one-shot secret provisioning, no network)
        sealforge-pcscd        (USB/CCID sidecar, usb profile only)
```

The artifact connection above is required by the application design. The
Compose files mount the named `artifacts` volume into **both** Web
(`/var/lib/sealforge/artifacts`) and worker — the upload → sign → download
path is fully wired.

## Components

### nginx

- **Role**: Public-facing HTTPS termination and request routing.
- **Technology**: Nginx.
- **Access**: TLS certificate/private key and HTTP routing to `sealforge-web:8080` only.
- **Security**: Must not access token, PIN, PKCS#11 module, or Jsign.

### sealforge-web

- **Role**: Provides the asynchronous REST API, Blazor Admin UI, authentication, artifact upload/type detection, job creation/status, gated download, and retention processing.
- **Technology**: ASP.NET Core 10 / Blazor Interactive Server.
- **Access**: PostgreSQL, Web-only SecretProtector/DataProtection keys, public TLS metadata, shared artifact storage, and the worker's internal status/PIN API over the bridge network (shared-secret authenticated).
- **Security**: Must not contain or access token, PIN, PKCS#11 module, Jsign, or private keys.

### sealforge-worker-jsign

- **Role**: Polls the PostgreSQL queue, leases one job at a time, scans the input, performs key selection, signing, timestamping, verification, and artifact retention. Exposes the internal status API (`/api/v1/token-status`, `/api/v1/token-slots`, `/api/v1/pin/*`) to Web only, on the bridge network, authenticated with `INTERNAL_API_SECRET`.
- **Technology**: .NET 10 Worker Service + Java 17 + bundled Jsign 7.5.
- **Access**: Jsign executable, PKCS#11 middleware (mounted), encrypted PIN store + RAM lease (or legacy PIN file with the dev override), shared `app-secrets` volume (internal API secret, read-only), trust certificates (mounted), artifact storage volume.
- **Startup**: Runs by default in the base compose stack; only the USB sidecar (`sealforge-pcscd`) is gated behind the `usb` profile.
- **Security**: No public ports exposed. All sensitive resources are worker-only mounts.

### sealforge-worker-ca-init

- **Role**: One-shot, root-only trust-CA import. Validates `.crt` input from `${TRUST_DIR:-./trust}`, rebuilds the shared `ca-store` volume, exits. The worker starts only after `service_completed_successfully`.
- **Security**: `network_mode: none`, `cap_drop: ALL`, `no-new-privileges: true`, no secrets.

### sealforge-secret-init

- **Role**: One-shot, root-only secret provisioning. Generates `Worker__InternalApiSecret` (Web↔worker shared secret) and `sealforge_protector_key` (32 raw bytes) into the shared `app-secrets` volume on first start; idempotent (existing secrets never replaced). Web and worker start only after `service_completed_successfully`.
- **Security**: `network_mode: none`, `cap_drop: ALL`, `no-new-privileges: true`; runs root ONLY here — the Web and worker images have no root path.

### sealforge-pcscd

- **Role**: Dedicated PC/SC resource manager for physical USB-token deployments. Receives `/dev/bus/usb` (major 189 only); the worker never gets a device mapping.
- **Activation**: `docker-compose.usb.yml` override (activates the `usb` profile).
- **Security**: `network_mode: none`, `cap_drop: ALL`, read-only rootfs, no PIN/module/artifacts.

### postgres

- **Role**: Persistent storage for jobs and leases, audit/access events, users, API clients, signing assignments, protected authentication data, and runtime configuration.
- **Security**: Must not store the token PIN, signing/TLS private keys, Web key files, or artifact bytes.

### artifact filesystem

- **Role**: Local filesystem backing for uploaded inputs and signed outputs through `IArtifactStorage`/`LocalArtifactStorage`.
- **Required access**: Web writes uploads and serves gated downloads; worker reads inputs and writes outputs.
- **Deployment**: The `artifacts` named volume is mounted into both Web and worker at `/var/lib/sealforge/artifacts`.

## Data Flow

### Signing Job Lifecycle

1. The client sends a multipart `POST /api/v1/signing-jobs` request through the reverse proxy with Bearer API-key authentication.
2. Web stores the input in its configured artifact path, detects the artifact type from the stored bytes, creates a `SigningJob`, transitions it to `Queued`, and persists it in PostgreSQL.
3. Web returns `201 Created` with the job ID and status resource location.
4. The worker polls PostgreSQL, acquires a lease on the oldest available `Queued` job, and transitions it to `Processing`.
5. The worker resolves the input reference from artifact storage, runs the scanner and key-access checks, then signs, timestamps, and verifies the artifact.
6. On success, the worker stores an output reference and persists `ReadyForDownload`. A stage or tool failure persists a non-downloadable failure state; a key-access failure can persist `BlockedByTokenState`.
7. The client polls `GET /api/v1/signing-jobs/{jobId}` and downloads through `GET /api/v1/signing-jobs/{jobId}/download`. Web serves bytes only when `DownloadGate` sees `ReadyForDownload`.

## V1 Architecture Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Deployment | Docker Compose | Simple, reproducible, single-host |
| Signing tool | Bundled Jsign 7.5 | Cross-platform Java-based signing with a pinned artifact |
| Key access | PKCS#11 | Hardware token support |
| Queue | PostgreSQL lease-based polling | No extra infrastructure; one job at a time in V1 |
| Storage | Local filesystem through `IArtifactStorage` | Simple; no external S3 dependency; Web and worker require the same backing path |
| Auth | Realm-based authentication + mandatory TOTP | Built-in local realm plus explicit LDAP realm records; provider integration fails closed when unavailable |
| Audit/access | PostgreSQL audit_events + access_events | Security audit covers admin actions, worker signing/token lifecycle, admin password reset/MFA reset, and retention sweeps; API/status polling is recorded separately as access activity |
| API | REST (async only) | No synchronous sign-and-wait |

## Out of Scope (V1)

- Multi-worker orchestration
- External artifact repository / NuGet server
- Jenkins/GitLab/TeamCity plugins
- Cloud signing services (Azure Key Vault, AWS KMS, etc.)
- Hardware Security Module (HSM) beyond PKCS#11 tokens
