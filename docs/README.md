# SealForge documentation

**Sign code, keep your keys.** SealForge is an auditable PKCS#11 code signing
infrastructure that operates with explicit certificate-use permissions.

## Contents

- [Installation options](installation.md) — One-command TUI, verified release, and manual Docker Compose

- Brand identity — SealForge meaning and source/runtime boundaries
- [Architecture](architecture.md) — Components and data flow
- [Signing Permissions design](signing-permissions-design.md) — Token inventory, certificate permissions, and fail-closed signing
- [Upgrading incompatible installations](signing-permissions-upgrade.md) — Backup, migration prerequisites, and explicit reset procedure
- [Security model](security-model.md) — Authorization boundaries, ownership, MFA, PIN, and hardening
- [Docker Compose deployment](deployment-docker-compose.md) — Infrastructure and bootstrap setup; runtime settings live in UI + PostgreSQL
- [Terminal TUI installer](tui-installer.md) — Step-by-step install, reconfigure and uninstall over SSH
- [API reference](api.md) — Explicit assignmentId, job states, and owner-only download
- [Operations](operations.md) — Health checks and troubleshooting
- [PIN protection and lifecycle](pin-file-guide.md) — Browser-side encryption, encrypted storage, and short-lived RAM lease
- [CA trust store](trust-store-guide.md) — Providing and importing CA certificates
- [Release signing and bootstrap trust](release-signing.md) — Independent hash register, signed bundle, and pinned image identity
- [Docker Hub repository descriptions](docker-hub/README.md) — Public image descriptions, version policy, and links
- [Tests](testing.md) — Unit, PostgreSQL integration, security, regression, and SoftHSM coverage
- [Physical token E2E](physical-token-smoke-test.md) — Real API/Worker flow; not counted as passing without physical hardware
- [Local development](development.md) — Build, debug, and SoftHSM fixtures

## Quick links

- [Main README](../README.md)
- [Changelog](../CHANGELOG.md)
- [Main Compose file](../docker-compose.yml)
- [Nginx configuration](../deploy/nginx/default.conf)
