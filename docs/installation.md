# Installation alternatives

The default onboarding experience is the [interactive TUI installer](tui-installer.md). This page is for operators who need a **verified release** or prefer to manage Docker Compose manually.

## Option 1 — Interactive TUI (default)

Run on a Linux host from an interactive terminal or SSH session:

```bash
curl -fsSL https://raw.githubusercontent.com/SealForgeProject/sealforge/main/bootstrap.sh | sudo bash
```

The convenience bootstrap requires `git`. It clones or fast-forwards the public `main` branch in `/opt/sealforge-tui-source` and launches `scripts/installer/sealforge-tui.sh`, restoring stdin from `/dev/tty` so the menu works even when the bootstrap itself was piped to Bash. The checkout persists for later runs. If the checkout has local changes or an unexpected origin, the bootstrap stops rather than overwriting it.

The TUI can use a local source build or release-tag + digest-pinned Docker Hub images. Those image digests must come from the release register; no mutable tag-only production references are accepted. Read the [TUI guide](tui-installer.md) for TLS, USB hotplug, settings, updates, and uninstallation.

**Security trade-off:** `curl | sudo bash` executes remotely retrieved code with root privileges. Both the bootstrap script and the source checkout follow the **mutable `main` branch**, and this convenience path does not perform the signed release-manifest verification. Choose the verified method below when a signed release and independent provenance checks are required.

## Option 2 — Verified signed release

The existing `install.sh` path verifies a minisign-signed release manifest, the archive contents, and the release's file modes before deployment. To secure the initial bootstrap, obtain the `install.sh` SHA-256 from the **independent, out-of-band release register**, not from the same download session.

```bash
EXPECTED_INSTALL_SHA256='<SHA-256 from the independent release register>'
curl -fsSL -o install.sh https://github.com/SealForgeProject/sealforge/releases/latest/download/install.sh
printf '%s  %s\n' "$EXPECTED_INSTALL_SHA256" install.sh | sha256sum --check --strict
bash ./install.sh
```

This is the trust-anchored path and is separate from the TUI. It builds from the verified release source by default. Detailed prerequisites, signature verification, rollback, and uninstallation: [release signing and bootstrap trust](release-signing.md) and [Docker Compose deployment](deployment-docker-compose.md).

## Option 3 — Manual Docker Compose

For manual management, prepare a clean copy of the official source or authenticated release bundle, install Linux Docker Engine and Docker Compose, configure production credentials/TLS, and use the appropriate Compose overlays. The **full supported procedure** is in the [Docker Compose deployment guide](deployment-docker-compose.md). Do not use local-development defaults in production.

The base Compose file is for source builds/development; `docker-compose.prod.yml` requires verified image **version + SHA-256 index digests**, while `docker-compose.usb.yml` enables physical USB token access through the isolated PC/SC sidecar. Run `deploy/scripts/verify-production-images.sh` before a production pull.

## After installation

Open the HTTPS endpoint, retrieve the initial setup code using the TUI or Web container logs, complete administrator setup, configure your PKCS#11 provider and RFC 3161 timestamp authority, enroll the token/certificates, and grant explicit signing permissions. See [operations](operations.md) and [physical-token verification](physical-token-smoke-test.md).
