# SealForge documentation

**Sign code, keep your keys.** SealForge is an auditable PKCS#11 code-signing
infrastructure that operates with explicit certificate-use permissions.

End-user product information, downloads, and user guides live on
[getsealforge.com](https://getsealforge.com). This directory is the technical
reference for operators, integrators, and developers.

## Operator guides

- [Installation](operator/installation.md) — One-command TUI installer and manual
  Docker Compose option.
- [Terminal TUI installer](operator/tui-installer.md) — Install, reconfigure,
  update, inspect status/logs, manage TLS certificates, and uninstall over SSH.
- [Docker Compose deployment](operator/deployment-docker-compose.md) — Manual
  production deployment, TLS, PostgreSQL, secrets, image pinning, USB token and
  PKCS#11 configuration.
- [Operations](operator/operations.md) — Health checks, backup/restore,
  uninstall, admin recovery, and troubleshooting.
- [Release signing and bootstrap trust](operator/release-signing.md) — Signed
  TUI bundle, offline image publication, and the protected release register.
- [Physical token end-to-end test](operator/physical-token-smoke-test.md) — Real
  API/Worker flow; not counted as passing without physical hardware.
- [CA trust store](operator/trust-store.md) — Providing and importing CA
  certificates.
- [PIN protection and lifecycle](operator/pin-protection.md) — Browser-side
  encryption, encrypted storage, and short-lived RAM lease.

## Developer guides

- [Local development](developer/development.md) — Build, debug, SoftHSM
  fixtures, and development troubleshooting.
- [Tests](developer/testing.md) — Unit, PostgreSQL integration, security,
  regression, and SoftHSM coverage.
- [Architecture](developer/architecture.md) — Components, data flow, and current
  limitations.
- [Security model](developer/security-model.md) — Authorization boundaries,
  ownership, MFA, PIN, hardening, and trust boundaries.
- [API reference](developer/api.md) — Explicit `assignmentId`, job states,
  owner-only download.

## Contracts and design

- [Signing Permissions](contracts/signing-permissions.md) — Token inventory,
  certificate permissions, and fail-closed signing.
- [Signing Permissions upgrade](contracts/signing-permissions-upgrade.md) —
  One-time backup, migration prerequisites, and explicit reset procedure.
- [Tokens UI contract](contracts/tokens-ui.md) — Token inventory and enrollment
  behavior.
- [Modal layout](contracts/modal-layout.md) — Shared dialog regions,
  destructive-action confirmations, and styling contract.

## Publishing

- [Docker Hub repository descriptions](publishing/docker-hub/README.md) — Public
  image descriptions, version policy, and links.

## Quick links

- [Main README](../README.md)
- [Contributing](../CONTRIBUTING.md)
- [Security policy](../SECURITY.md)
- [Main Compose file](../docker-compose.yml)
- [Nginx configuration](../deploy/nginx/conf.d/default.conf)
