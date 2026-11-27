# Changelog

## Unreleased

### Added
- **One-command TUI bootstrap (`bootstrap.sh`)** — fetches or fast-forwards the
  public source checkout and launches `sealforge-tui.sh` with an interactive
  terminal. The convenience path follows `main` and is not signed-release
  verification; see [installation options](docs/installation.md).
- **Certificate inventory and Signing Permissions** — complete public and
  PIN-protected X.509 inventory with persistent token/certificate identities and
  no default certificate; explicit certificate-use permission for one user or
  API client; immutable permission revision/owner/target binding; exact native
  key proof and permission-bound SHA-256 signer verification.
- **Terminal TUI installer/manager (`sealforge-tui.sh`)** — install,
  reconfigure, status/logs, setup-code display, TLS restart, deployment-file
  sync, and uninstall over SSH; local source build or digest-pinned Docker Hub
  images with base/prod/USB overlay selection; `--dry-run`, `--self-test`, and a
  non-destructive contract harness.
- **Host-aware production image preflight** — accepts `linux/amd64` (primary)
  and `linux/arm64` (alternative) and fails closed when the selected manifest
  does not publish the host platform.
- **Signed installer and uninstaller** — download-then-verify, Linux/Docker/
  Compose preflight, optional USB hotplug setup, fail-closed health
  verification, protected `.env` backup, and explicit data-removal flags.
- **Encrypted PIN store** — browser WebCrypto AES-256-GCM/RSA-OAEP encryption,
  a worker-only owner-readable envelope/key, and short-lived zeroized tmpfs
  leases. No plaintext PIN file or development fallback.
- **Automatic secret provisioning** — the one-shot `sealforge-secret-init`
  service generates the internal API secret and SecretProtector key into the
  `app-secrets` volume on first start.
- **USB token hotplug** — pcsc-lite 2.4.1 source build, a root-owned
  udev/systemd helper that performs a bounded direct pcscd restart without
  restarting the signing worker, and PC/SC reachability diagnostics.
- **Admin Tokens** — relational physical-token registration and complete
  certificate inventory; Add Token wizard (Scan & Select → PIN → Verify & Save)
  with automatic discovery.
- **Worker internals** — `/api/v1/token-slots` discovery with child-process
  isolation, shared-secret authentication on every internal path except
  `/health`, and a stale-lease startup sweep.

### Changed
- **Realms are provider-neutral and fully manageable** — a persisted provider
  type (`Local`/`LDAP`), one visible `Name`, and a single `Enabled` state replace
  the technical name and login-visibility flags. `/admin/realms` has a generic
  Add menu, inline LDAP edit, guarded deletion with account-impact confirmation,
  and no provider-specific table columns. Realm selection and user creation use
  IDs; deleted realms can no longer authenticate. Stored bind secrets are never
  reused for a changed target. UI tests now use accessible roles, labels, and
  visible text instead of test-only attributes.
- **Release manifest is generated at release time** — the stale checked-in
  `install-manifest.sha256` is removed; `build-release.sh --check` emits the
  canonical manifest, and a signed build still requires it to be tracked at HEAD
  and to match the generated content.
- **UI + PostgreSQL is the sole source for runtime signing settings** —
  module/slot/certificate selection, timestamp URL, and PIN persistence have no
  ENV override; the plaintext PIN file path and `SECRETS_DIR` mount are removed.
  See [the upgrade guide](docs/signing-permissions-upgrade.md).
- **Admin and health UI** — Admin list filters and add/details modals
  standardized; Health layout is two rows of five cards; the Tokens and Health
  pages refresh every 25 seconds.
- **Jsign 7.5** bundled in the worker image (was 6.0), pinned with SHA-256.
- **Worker runs by default** — only the physical-USB `pcscd` sidecar is
  profile-gated.
- **Test suite cleanup** — consolidated redundant/archaeology tests and replaced
  compose/Dockerfile/doc line scans with structured parsing; runtime behavior
  unchanged.
- **Linux-only scope** — Windows/WSL2 support claims and the PowerShell smoke
  wrapper are removed.

### Fixed
- **DataProtection key persistence** — the cookie/antiforgery key ring now lives
  on the web-only `dataprotection-keys` volume in the base and production
  Compose files. Previously it sat in the container writable layer, so every
  recreate signed all sessions out and invalidated outstanding form tokens.
- **LDAP startup log noise** — the web runtime image installs
  `libgssapi-krb5-2`, so `System.DirectoryServices.Protocols` no longer logs a
  failed `libgssapi_krb5.so.2` probe. Basic and Anonymous binds are unchanged.
- **Rate-limit unlock** — the Admin → Rate Limits "Unlock" action now removes
  the block through the durable persistence path instead of a swallowed browser
  HTTP call, and requires fresh MFA: a stale verification asks for a one-time
  TOTP code and retries the same unlock. `POST /admin/rate-limits/unlock`
  rejects stale MFA with `403`.
- **Upload-size env wiring** — the Web service honors
  `SEALFORGE_MAX_UPLOAD_SIZE` with the documented bare-MiB form and the nginx
  +5 MiB margin.
- **PKCS#11 modules dialog** — minimal fixed-layout table; long paths wrap,
  the list scrolls, and load results no longer reflow the dialog.
- **Session timeout UI** — the idle-timeout row is capped at the absolute
  session deadline, and the last-5-minutes warning is dismissible without
  extending the deadline.
- **Token wizard reliability** — bounded child-process probes, serialized
  discovery, and stale-while-revalidate metadata under hardware contention.
- **Token wizard clarity** — scan and save messages render only inside their
  steps; module details live on the Health page.

### Security
- **Docker Hub publication** — secret-free offline operator process; the
  GitHub notice workflow has no tag trigger, registry login, or image push.
  Production Compose requires the release version and three image index digests
  and fails closed through the preflight.
- **Signed release publication** — runs offline with a pinned tag signer, a
  canonical manifest v2, and independent `install.sh`/`uninstall.sh` checksum
  verification. Repository workflows never receive signing secrets.
- **Token/key re-enable** — requires fresh MFA and writes a sanitized
  `AuditEvent`; host swap produces an advisory health warning.
- **Security review hardening** — fail-closed fallbacks, 400s on invalid input,
  restrictive file modes, DOM cleanup, legacy DTO removal, and health
  fail-open fixes.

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
