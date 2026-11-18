# SealForge documentation

**Sign code, keep your keys.** SealForge is an auditable PKCS#11 code-signing
infrastructure that operates with explicit certificate-use permissions.

End-user product information, downloads, and user guides live on
[getsealforge.com](https://getsealforge.com). This directory is the technical
reference for operators and developers.

## Installation and deployment

- [Installation options](installation.md) — One-command TUI, verified signed
  release, and manual Docker Compose
- [Terminal TUI installer](tui-installer.md) — Install, reconfigure, update,
  status/logs, TLS restart, and uninstall over SSH
- [Docker Compose deployment](deployment-docker-compose.md) — Manual production
  deployment, TLS, PostgreSQL, secrets, image pinning, USB token and PKCS#11
  configuration
- [Operations](operations.md) — Health checks, backup/restore, uninstall, admin
  recovery, and troubleshooting
- [Release signing and bootstrap trust](release-signing.md) — Signed bundle,
  minisign trust anchor, offline image publication, and the protected release
  register
- [Physical token end-to-end test](physical-token-smoke-test.md) — Real
  API/Worker flow; not counted as passing without physical hardware

## Technical reference

- [Architecture](architecture.md) — Components, data flow, and current
  limitations
- [Security model](security-model.md) — Authorization boundaries, ownership,
  MFA, PIN, hardening, and trust boundaries
- [API reference](api.md) — Explicit `assignmentId`, job states, owner-only
  download
- [Signing Permissions design](signing-permissions-design.md) — Token inventory,
  certificate permissions, and fail-closed signing
- [PIN protection and lifecycle](pin-file-guide.md) — Browser-side encryption,
  encrypted storage, and short-lived RAM lease
- [CA trust store](trust-store-guide.md) — Providing and importing CA
  certificates
- [Docker Hub repository descriptions](docker-hub/README.md) — Public image
  descriptions, version policy, and links

## Development

- [Local development](development.md) — Build, debug, SoftHSM fixtures, and
  development troubleshooting
- [Tests](testing.md) — Unit, PostgreSQL integration, security, regression, and
  SoftHSM coverage
- [Tokens UI contract](tokens-page-design.md) — Token inventory and enrollment
  behavior
- [Modal layout](modal-layout.md) — Shared dialog regions and styling contract
- [Upgrading incompatible installations](signing-permissions-upgrade.md) —
  Backup, migration prerequisites, and explicit reset procedure

## Quick links

- [Main README](../README.md)
- [Changelog](../CHANGELOG.md)
- [Main Compose file](../docker-compose.yml)
- [Nginx configuration](../deploy/nginx/default.conf)
