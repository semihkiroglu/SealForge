# SealForge Architecture

## System Overview

SealForge follows a layered architecture with strict separation of concerns:

```
┌─────────────────────────────────────────────────────┐
│                    reverse-proxy                     │
│              (HTTPS termination, routing)            │
├──────────────────────┬──────────────────────────────┤
│    sealforge-web     │   sealforge-worker-jsign     │
│  REST API / Admin UI │   Jsign signing/verify       │
│  Auth / Session      │   PKCS#11 key access         │
│  Job orchestration   │   Queue processing           │
├──────────────────────┴──────────────────────────────┤
│                     postgres                         │
│            Jobs / Audit / Users / Config             │
└─────────────────────────────────────────────────────┘
```

## Components

### reverse-proxy

- **Role**: Public-facing HTTPS termination and request routing.
- **Technology**: Nginx (or compatible reverse proxy).
- **Security**: Must not access token, PIN, PKCS#11 module, or Jsign.

### sealforge-web

- **Role**: Provides REST API, Blazor Admin UI, authentication, and job orchestration.
- **Technology**: ASP.NET Core 10 / Blazor Server.
- **Security**: Must not contain or access token, PIN, PKCS#11 module, Jsign, or private keys.

### sealforge-worker-jsign

- **Role**: Background signing job processor using Jsign.
- **Technology**: .NET Worker Service + Jsign (bundled).
- **Access**: Jsign executable, PKCS#11 middleware (mounted), PIN file (mounted), trust certificates (mounted), artifact storage volume.
- **Security**: No public ports exposed. All sensitive resources are worker-only mounts.

### postgres

- **Role**: Persistent storage for jobs, audit log, users, API clients, signing assignments, and runtime configuration.
- **Security**: Must not store token PIN.

## Data Flow

### Signing Job Lifecycle

```
Client                  SealForge Web                 Worker                Postgres
  │                         │                           │                     │
  │  POST /signing-jobs     │                           │                     │
  ├────────────────────────►│                           │                     │
  │  202 Created (jobId)    │                           │                     │
  │◄────────────────────────┤                           │                     │
  │                         │  INSERT job (Created)     │                     │
  │                         ├──────────────────────────►│                     │
  │                         │                           │                     │
  │                         │                           │  Poll for queued    │
  │                         │                           │◄────────────────────┤
  │                         │                           │                     │
  │                         │                           │  UPDATE→Processing  │
  │                         │                           ├────────────────────►│
  │                         │                           │                     │
  │                         │                           │  Sign + Timestamp   │
  │                         │                           │  + Verify           │
  │                         │                           │                     │
  │                         │                           │  UPDATE→Ready/      │
  │                         │                           │   Failed            │
  │                         │                           ├────────────────────►│
  │                         │                           │                     │
  │  GET /signing-jobs/{id} │                           │                     │
  ├────────────────────────►│                           │                     │
  │◄────────────────────────┤                           │                     │
  │  { status: "Ready..."}  │                           │                     │
  │                         │                           │                     │
  │  GET /signing-jobs/{id} │                           │                     │
  │       /download         │                           │                     │
  ├────────────────────────►│                           │                     │
  │  signed artifact        │                           │                     │
  │◄────────────────────────┤                           │                     │
```

## V1 Architecture Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Deployment | Docker Compose | Simple, reproducible, single-host |
| Signing tool | Jsign | Cross-platform Java-based signing |
| Key access | PKCS#11 | Hardware token support |
| Queue | PostgreSQL | No extra infrastructure; single DB |
| Storage | Local filesystem (volume) | Simple; no external S3 dependency |
| Auth | Realm-based authentication + mandatory TOTP | Built-in local realm plus explicit LDAP realm records; provider integration fails closed when unavailable |
| Audit/access | PostgreSQL audit_events + access_events | Security audit covers admin actions, worker signing/token lifecycle, admin password reset/MFA reset, and retention sweeps; API/status polling is recorded separately as access activity |
| API | REST (async only) | No synchronous sign-and-wait |

## Out of Scope (V1)

- Multi-worker orchestration
- External artifact repository / NuGet server
- Jenkins/GitLab/TeamCity plugins
- Cloud signing services (Azure Key Vault, AWS KMS, etc.)
- Hardware Security Module (HSM) beyond PKCS#11 tokens
