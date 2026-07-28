# SealForge Documentation

Welcome to the SealForge documentation. This is the internal code signing gateway for automated, auditable, hardware-backed signing of software artifacts.

## Contents

- **[Architecture](architecture.md)** — System design, components, and data flow
- **[Security Model](security-model.md)** — Security boundaries, threat model, and hardening
- **[Docker Compose Deployment](deployment-docker-compose.md)** — Deployment guide with Compose
- **[API Reference](api.md)** — REST API specification with examples
- **[Operations Guide](operations.md)** — Day-2 operations, health checks, and troubleshooting
- **[PIN File Guide](pin-file-guide.md)** — Token PIN creation, permissions, and mounting
- **[Trust Store Guide](trust-store-guide.md)** — CA trust certificate provisioning and import
- **[Testing](testing.md)** — Test policy, full verification, and Docker requirements
- **[Local Development & Debugging](development.md)** — Local dev setup, debugging, SoftHSM signing, and troubleshooting

## Quick Links

- [Root README](../README.md) — Project overview and quick start
- [Changelog](../CHANGELOG.md) — Release history and version notes
- [Docker Compose File](../docker-compose.yml) — Canonical deployment definition
- [Reverse Proxy Config](../deploy/nginx/default.conf) — Example nginx configuration
