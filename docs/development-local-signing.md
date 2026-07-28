# Local Signing with SoftHSM for Development

The production signing pipeline uses a hardware PKCS#11 token (SafeNet eToken,
`libeToken.so`). For local testing without a hardware token, you can use
**SoftHSM2** — a software implementation of a PKCS#11 interface.

## Prerequisites

```bash
sudo apt-get install softhsm2 opensc openssl
```

## Quick Start

The test infrastructure includes a working SoftHSM token setup. To initialize a
token for local development:

```bash
# Option A: Use the CI smoke test script (sets up everything)
bash tests/ci/smoke-test-softhsm.sh

# Option B: Use the test fixture setup
bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh
```

Both scripts create a temporary SoftHSM token directory, generate an RSA 2048
key pair, and import a self-signed code-signing certificate. The output
includes the certificate thumbprint needed to configure the worker.

## Running the Worker with SoftHSM

The main `docker-compose.yml` is configured for production (hardware HSM).
Override the worker's PKCS#11 settings via environment variables:

```bash
# Point to SoftHSM instead of the hardware token
export Worker__Pkcs11ModulePath=/usr/lib/softhsm/libsofthsm2.so
export Worker__CertificateThumbprint=<thumbprint-from-setup>
export Worker__PinSecretFilePath=<path-to-pin-file>
export Worker__TimestampUrl=""
export SOFTHSM2_CONF=<path-to>/softhsm2.conf

docker compose up -d
```

Alternatively, create a `.env` file in the project root:

```
Worker__Pkcs11ModulePath=/usr/lib/softhsm/libsofthsm2.so
Worker__CertificateThumbprint=85AADC6657F7BE59F4462174EF50AAB4A4AE3F54
Worker__PinSecretFilePath=./secrets/token_pin
Worker__TimestampUrl=
SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf
```

> The worker will not start without a valid PKCS#11 module. For development
> that does not involve the signing pipeline, you can ignore this and run only
> the web service (`docker compose up -d sealforge-web postgres`).

## CI

The CI pipeline (`.github/workflows/test.yml`) installs SoftHSM and sets up
the token directly on the runner via `apt-get` + shell scripts. It does not
use Docker Compose.
