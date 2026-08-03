# Trust Store Guide

This document describes how the dedicated one-shot CA init container adds
operator-approved CA certificates to the read-only trust store consumed by the
SealForge worker.

## Purpose and Boundary

The root-only `sealforge-worker-ca-init` service imports mounted CA certificates
and exits successfully before Compose starts the long-running worker. The
resulting named volume is available to the operating system, installed
trust-store hooks, the Java runtime when its Debian hook is present, and tools
that use those stores. The worker starts directly as UID/GID `1654:1654` and
never performs trust maintenance.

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

Inspect each certificate before deployment and make the public CA input readable by
the capability-free init container:

```bash
chmod 0755 trust
chmod 0644 trust/*.crt
openssl x509 -in trust/organization-root-ca.crt \
  -noout -subject -issuer -fingerprint -sha256
```

## Accepted Input

The current container import path reliably supports:

- PEM-encoded X.509 CA certificates
- a `.crt` filename extension
- exactly one certificate per file

Important implementation details:

- The init script scans only `*.crt` files. Files with a `.pem` extension are rejected with a warning — Debian's `update-ca-certificates` processes only files ending in `.crt` in its configured local certificate directory. Rename a single-certificate PEM file to `.crt` before mounting it.
- Each `.crt` file is validated with `openssl x509 -noout` before import. Files that fail validation (DER, PKCS#7, private keys, multi-certificate bundles) are rejected without printing their contents.
- Validation is transactional: if any candidate is rejected, the init container exits non-zero before changing the shared CA store, and Compose does not start the worker.
- Stale `sealforge-*` anchors from prior runs are cleaned before each import. Removed or replaced certificates therefore do not persist after the one-shot importer is rerun.

Do not place private keys, PKCS#12 files, token certificates containing private material, or unrelated secrets in `trust/`.

## Docker Compose Mount

`docker-compose.yml` allows the host directory to be overridden while keeping the container path fixed:

```yaml
sealforge-worker-ca-init:
  volumes:
    - ${TRUST_DIR:-./trust}:/etc/ssl/certs/sealforge:ro
    - ca-store:/etc/ssl/certs

sealforge-worker-jsign:
  volumes:
    - ca-store:/etc/ssl/certs:ro
```

Only the one-shot init container mounts the operator input directory. The
worker sees the generated `ca-store` volume read-only; Web, nginx, postgres,
and the dedicated physical-token pcscd sidecar see neither trust input nor
generated store.

## One-Shot CA Import

Compose runs `/usr/local/bin/sealforge-import-trust.sh` as the actual entrypoint
of `sealforge-worker-ca-init`. The service runs as root because it must maintain
`/etc/ssl/certs`, invoke distribution trust-store hooks, and own the generated
volume; it has `cap_drop: ALL`, `no-new-privileges:true`, and
`network_mode: none`. Its ephemeral root filesystem remains writable because
Debian's `ca-certificates-java` hook processes dpkg trigger state while updating
the Java trust store; the long-running worker and pcscd sidecar remain
read-only.

The script:

1. Scans the read-only `/etc/ssl/certs/sealforge/` input for `.crt` files only (`.pem` files are rejected with a warning).
2. Validates the complete PEM envelope and X.509 payload and stages each accepted file outside the shared volume.
3. Exits without changing the store if any candidate is rejected; otherwise, cleans stale managed anchors from `/etc/ssl/certs/sealforge-local/` and stale `sealforge-*.pem` links.
4. Installs the fully validated set into `/etc/ssl/certs/sealforge-local/` in the shared volume, using a `sealforge-` prefix and mode `0644`.
5. Runs `update-ca-certificates --fresh` with that persistent local-certificate directory, even when the approved set is empty. This removes revoked/withdrawn anchors and rebuilds `/etc/ssl/certs/ca-certificates.crt` plus installed distribution hooks.
6. Exits. Compose starts the worker only after `service_completed_successfully`.

Keeping custom anchors in the shared volume is important: symlinks must resolve
inside the separate worker container, not into the init container's ephemeral
root filesystem. The worker mount is read-only. Docker cannot express a
portable per-mount `noexec` option for named volumes, so imported regular files
are non-executable (`0644`) and the worker also has a read-only root filesystem,
no capabilities, and `no-new-privileges:true`.

## Apply Trust Changes

Validate every new certificate, rerun the one-shot importer against the shared
volume, then restart the worker:

```bash
docker compose run --rm --no-deps sealforge-worker-ca-init
docker compose restart sealforge-worker-jsign
docker compose logs sealforge-worker-jsign
```

Use the same `-f` file list as the running deployment when invoking these
commands. Restarting only the worker does **not** re-import trust. The importer
cleans stale managed anchors and rebuilds the bundle even when no approved
`.crt` files remain, so certificate removal is applied without deleting the
named volume. An empty selected `TRUST_DIR` therefore intentionally removes all
custom SealForge anchors; verify the resolved host path before rerunning the
importer.

## Verify the Import

First confirm the generated, read-only copy is present without printing its
encoded body:

```bash
docker compose exec sealforge-worker-jsign \
  openssl x509 -in /etc/ssl/certs/sealforge-local/sealforge-organization-root-ca.crt \
  -noout -subject -issuer -fingerprint -sha256
```

Then verify a mounted root certificate against the rebuilt CA bundle:

```bash
docker compose exec sealforge-worker-jsign \
  openssl verify \
  -CAfile /etc/ssl/certs/ca-certificates.crt \
  /etc/ssl/certs/sealforge-local/sealforge-organization-root-ca.crt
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
- Keep the generated store read-only in the worker. Never run the worker or the pcscd sidecar with `privileged: true`; physical USB access uses the dedicated least-privilege sidecar described in the deployment guide.
- Review certificate subject, issuer, validity, fingerprint, and purpose before import. A malicious or overly broad root can subvert trust decisions inside the worker.
- Private/internal enterprise CAs are valid production choices when they are governed and deployed to the required clients and services. They are not limited to test environments.
- Rerun the one-shot importer, restart the worker, and repeat import verification after certificate removal or replacement.
