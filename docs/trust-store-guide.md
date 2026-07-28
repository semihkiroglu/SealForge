# Trust Store Guide

This document describes how to add operator-approved CA certificates to the SealForge worker container's operating-system trust store.

## Purpose and Boundary

The worker entrypoint imports mounted CA certificates before starting the .NET worker. The resulting trust store is available to the operating system, installed trust-store hooks, the Java runtime when its Debian hook is present, and tools that use those stores.

This mount is **not** a private-key store and does not provide the code-signing certificate chain to Jsign. Every certificate imported here becomes a trust anchor or chain-building input inside the worker, so write access to the host directory is security-sensitive even though CA certificates are public material. The worker passes the rebuilt bundle to its signature verifiers; importing a CA alone is not a substitute for successful artifact verification.

## Directory Structure

Place one PEM-encoded X.509 certificate in each `.crt` file:

```text
sealforge-deployment/
└── trust/
    ├── organization-root-ca.crt
    ├── organization-issuing-ca.crt
    └── timestamp-service-ca.crt
```

Inspect each certificate before deployment:

```bash
openssl x509 -in trust/organization-root-ca.crt \
  -noout -subject -issuer -fingerprint -sha256
```

## Accepted Input

The current container import path reliably supports:

- PEM-encoded X.509 CA certificates
- a `.crt` filename extension
- exactly one certificate per file

Important implementation details:

- The entrypoint scans only `*.crt` files. Files with a `.pem` extension are rejected with a warning — Debian's `update-ca-certificates` processes only files ending in `.crt` under `/usr/local/share/ca-certificates`. Rename a single-certificate PEM file to `.crt` before mounting it.
- Each `.crt` file is validated with `openssl x509 -noout` before import. Files that fail validation (DER, PKCS#7, private keys, multi-certificate bundles) are rejected without printing their contents.
- Stale `sealforge-*` anchors from prior runs are cleaned before each import. This means removed or replaced certificates do not persist in the CA store across container restarts without requiring a full recreation.

Do not place private keys, PKCS#12 files, token certificates containing private material, or unrelated secrets in `trust/`.

## Docker Compose Mount

`docker-compose.yml` allows the host directory to be overridden while keeping the container path fixed:

```yaml
sealforge-worker-jsign:
  volumes:
    - ${TRUST_DIR:-./trust}:/etc/ssl/certs/sealforge:ro
```

`docker-compose.prod.yml` uses `./trust:/etc/ssl/certs/sealforge:ro`. The Web and reverse-proxy containers do not mount this worker trust directory.

## Worker Startup Import

The worker image intentionally starts the entrypoint as root for trust-store maintenance and then drops privileges to `APP_UID` before launching the .NET process.

At container startup, `deploy/docker/worker/entrypoint.sh`:

1. Cleans up stale `sealforge-*` anchors in `/usr/local/share/ca-certificates/` and `/etc/ssl/certs/` from prior runs.
2. Scans `/etc/ssl/certs/sealforge/` for `.crt` files only (`.pem` files are rejected with a warning).
3. Validates each `.crt` with `openssl x509 -noout` — DER, PKCS#7, private keys, and multi-certificate bundles are rejected without printing their contents.
4. Copies validated files into `/usr/local/share/ca-certificates/` with a `sealforge-` prefix.
5. Runs `update-ca-certificates --fresh` when at least one certificate was imported. The command rebuilds `/etc/ssl/certs/ca-certificates.crt` and runs installed distribution hooks.
6. Resolves `APP_UID` to the runtime user and starts `SealForge.Worker.Jsign.dll` as that non-root user.

The read-only mount prevents the container from changing the host files. Root is required only for copying into the container trust store; the long-running worker is non-root.

## Apply Trust Changes

Validate every new certificate, then restart the worker:

```bash
docker compose restart sealforge-worker-jsign
docker compose logs sealforge-worker-jsign
```

The entrypoint cleans stale `sealforge-*` anchors before each import, so a restart is sufficient for adding, removing, or replacing certificates. Use `docker compose up -d --force-recreate sealforge-worker-jsign` only when you need a completely fresh container filesystem.

## Verify the Import

First confirm the certificate is visible through the read-only mount without printing its encoded body:

```bash
docker compose exec sealforge-worker-jsign \
  openssl x509 -in /etc/ssl/certs/sealforge/organization-root-ca.crt \
  -noout -subject -issuer -fingerprint -sha256
```

Then verify a mounted root certificate against the rebuilt CA bundle:

```bash
docker compose exec sealforge-worker-jsign \
  openssl verify \
  -CAfile /etc/ssl/certs/ca-certificates.crt \
  /etc/ssl/certs/sealforge/organization-root-ca.crt
```

For an issuing/intermediate CA, mount its root as a separate `.crt` file and verify a representative leaf certificate with the complete intended chain. The previous guide's example passed a signed executable to `openssl verify`; that command expects X.509 certificate input, not an EXE, DLL, MSI, or NUPKG artifact.

## Artifact Verification

The signing pipeline uses this rebuilt bundle for every verification step and fails closed on an unsigned artifact, an untrusted signer, an untrusted timestamp signer, a missing timestamp, or a verifier execution error.

For EXE, DLL, and MSI artifacts, the worker uses the equivalent of:

```bash
docker compose exec sealforge-worker-jsign \
  osslsigncode verify \
  -in /var/lib/sealforge/artifacts/<artifact> \
  -CAfile /etc/ssl/certs/ca-certificates.crt \
  -TSA-CAfile /etc/ssl/certs/ca-certificates.crt
```

Both the signer certificate chain and the RFC 3161 timestamp chain must verify successfully. The worker does not use `-ignore-timestamp`, and it rejects output that does not explicitly report successful signer and timestamp verification.

For NuGet packages, the worker invokes `dotnet nuget verify --all <artifact.nupkg>` against the same system trust store. `--all` keeps NuGet signature validation comprehensive rather than accepting a package based on a partial check.

These commands are diagnostic equivalents of the worker behavior. Do not use a manually copied output artifact as evidence of success; the job must reach `ReadyForDownload` before it is eligible for download.

## Security Rules

- Restrict host write access to `trust/` to deployment administrators.
- Keep the mount read-only and do not run the worker with `privileged: true` unless a documented token-device requirement leaves no alternative.
- Review certificate subject, issuer, validity, fingerprint, and purpose before import. A malicious or overly broad root can subvert trust decisions inside the worker.
- Private/internal enterprise CAs are valid production choices when they are governed and deployed to the required clients and services. They are not limited to test environments.
- Recreate the worker after certificate removal or replacement and repeat the import verification.
