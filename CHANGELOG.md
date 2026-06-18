# Changelog

## v1.0.0-beta.3 (2026-06-18)

### Added
- **Nginx TLS termination** with certificate validation, runtime copy to tmpfs, and proxy header injection.
- **TLS metadata caching** in Web/API with fingerprint change detection, blocker message on restart-required state.
- **TLS health warnings** for self-signed certificates (local mode), expiry warnings, and fingerprint-change critical alerts.
- **Private/internal CA support**: AD CS and other internal CAs are fully supported; SealForge validates cert/key integrity but does not verify client browser trust.
- **Self-signed TLS mode** (`local-self-signed`) for local/demo/lab environments, generating certs into persistent `nginx-local-certs` volume.
- **Admin recovery commands**: `recover-admin` CLI for MFA-reset password generation and last-admin recovery.

### Changed
- **TLS default mode** is now `external`; `local-self-signed` requires explicit opt-in via `SEALFORGE_TLS_MODE` environment variable.
- **Certificate provisioning**: production certs use `./certs/fullchain.pem` and `./certs/key.pem` (legacy `sealforge.crt`/`sealforge.key` fallback supported).
- **Runtime certificate copies** live under `/run/nginx-certs` (tmpfs); live-mounted input files are not re-read after startup.
- **Nginx reverse proxy** exposes only port 443; port 80 is not exposed.
- **Web/API and Worker containers** never mount TLS private keys — only the reverse proxy has TLS key access.
- **Metadata proxy headers** (`X-SealForge-Tls-*`) contain no secrets; only public certificate attributes.
- **Default Docker Hub image tag** updated to `v1.0.0-beta.3`.

### Security
- Certificate validation is **fail-closed**: checks include file existence, parse validity, public-key match, validity period (notBefore/notAfter), and SAN match with `SEALFORGE_PUBLIC_URL` host.
- TLS private key is isolated to the reverse proxy container; Web/API and Worker never mount or read cert key material.
- Web/API detects TLS certificate fingerprint changes and blocks new signing jobs until restart.
- Worker token PIN and PKCS#11 access remain fully isolated from Web and reverse proxy.

### Fixed
- Public UI routing behind reverse proxy.
- Production Docker Compose defaults hardened.
- Default compose image tag aligned with `v1.0.0-beta.3`.

### Documentation
- Deployment guide updated for current Nginx TLS behavior, certificate paths, and mode explanation.
- Security model updated with TLS private key boundary and certificate trust clarification.
