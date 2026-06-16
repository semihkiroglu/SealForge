# Trust Store Guide

This document describes how to provide CA trust certificates for the SealForge worker's signing and verification operations.

## Overview

Trust certificates (CA bundles) are used by the worker during verification to build the certificate chain of signed artifacts. These certificates are **mounted** into the worker container and imported into the operating system trust store on startup.

## Directory Structure

Place trust certificates in the `trust/` directory of your deployment folder:

```
sealforge-deployment/
└── trust/
    ├── ca-bundle.crt       (primary CA bundle)
    ├── internal-ca.crt     (your internal CA, if applicable)
    └── ...                 (additional .crt or .pem files)
```

## Supported Formats

- PEM-encoded certificates (`.crt`, `.pem`)
- PKCS#7 certificate bundles
- Concatenated CA bundles (multiple certificates in one file)

## Mounting in Docker Compose

The trust directory is mounted **only** on the `sealforge-worker-jsign` service:

```yaml
sealforge-worker-jsign:
  volumes:
    - ./trust:/etc/ssl/certs/sealforge:ro
```

## Worker Startup Import

On worker container startup, the entrypoint script runs `update-ca-certificates` after copying the mounted trust certificates into the system trust store. This ensures that Jsign (running in a Java runtime) and the OS-level verification tools can validate certificate chains.

The import process:

1. Copies all `.crt` files from `/etc/ssl/certs/sealforge/` to the system CA directory.
2. Runs `update-ca-certificates --fresh` to rebuild the CA bundle.
3. Starts the SealForge worker process.

This happens automatically — no manual intervention is required.

## Verification

To verify that trust certificates are correctly imported:

```bash
# Check mounted certificates inside the container
docker compose exec sealforge-worker-jsign ls -la /etc/ssl/certs/sealforge/

# Verify a certificate is in the system store
docker compose exec sealforge-worker-jsign openssl verify -CApath /etc/ssl/certs /path/to/signed-file
```

## Security

- The trust directory is mounted read-only (`:ro`) to prevent tampering.
- Only the worker container has access to trust certificates.
- The web container must not mount the trust directory.
- Use internal CA certificates only for testing — production deployments should use publicly trusted CAs where possible.
