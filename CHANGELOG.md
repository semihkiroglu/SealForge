# Changelog

## Unreleased

### Certificate inventory and Signing Permissions
- Complete public/PIN-protected X.509 inventory with persistent token/certificate identities; no default or first-certificate selection.
- Explicit certificate-use permissions for one user or API client; shared certificates may have multiple principals.
- Immutable permission revision/owner/target job binding, queued revocation, exact native key proof and final permission-bound SHA-256 signer verification.
- UI + PostgreSQL is the sole runtime configuration source; no ENV fallback for signing settings and no compatibility layer for old signing state — aliases are inert and unbound old jobs stay unauthorized. See docs/signing-permissions-upgrade.md.
- Admin list filters and add/details modals standardized; Health desktop layout is two rows of five cards.

### Fixed
- **Upload-size env wiring**: the Web service now honors `SEALFORGE_MAX_UPLOAD_SIZE` instead of a hardcoded `1024m`; `.env.example` and deployment docs document the shared bare-MiB-integer form and the nginx +5 MiB margin.
- **PKCS#11 modules dialog now renders a minimal stable table (user-mandated)**: the per-module rows (path / load status / failure code + reason) moved from the generic label-value grid into a fixed-layout table — long module paths wrap inside their cell (`word-break: break-all`, `table-layout: fixed`), the list scrolls inside a capped-height container, and the dialog no longer reflows as modules load or fail. Content unchanged: every module listed with path, status, failure code, and reason, plus the PC/SC diagnostic row.
- **Idle timeout row follows the effective-deadline rule (user-mandated)**: the session card's "Idle timeout" value is now capped at the absolute session remaining — `min(idle, absolute)` — matching the header's effective countdown. Once the absolute limit is the smaller one, idle can no longer be extended, so the row shows the absolute value instead of a misleading larger idle number. Row color derives from the displayed (capped) value.
- **Absolute-session warning dialog is now dismissible (user-mandated)**: the last-5-minutes "Session expires in" dialog no longer traps the user — a "Dismiss" button closes it once per session so the remaining minutes stay usable, while the absolute deadline is NOT extended and the automatic sign-out at 00:00 still runs (dismissed warnings never re-open; the idle warning keeps its own schedule). Dialog text tightened to two lines: "Session expires in MM:SS" + "Security limit — you will be signed out automatically".
- **Add Token wizard messages moved into steps (user-mandated)**: the wizard-level alert at the top of the dialog is removed — scan/inventory messages render only inside the Scan & Select step (as the message, the token table, or the no-token guidance) and save/MFA errors render inside the Verify & Save step, so the same warning no longer appears twice.
- **Add Token wizard decluttered (user-mandated)**: removed the physical-connection checklist box, the PKCS#11 module status/warning alerts, and the loaded-library inventory box from the Scan & Select step — module details belong on the Health page (PKCS#11 modules card). The only module-related display left is the detected-token table, which now shows the module file name instead of the full path. The wizard is now just the scan status, the token list, or the no-token guidance.
- **Token wizard reliability under hardware contention**: native status/discovery calls run in bounded isolated child processes, with serialized probes and stale-while-revalidate UI metadata. OpenSC discovery is independent of the PostgreSQL-enrolled signing target; no ENV selector is read.

### Security / Deployment
- **DEVOPS-004-R6 Docker Hub trust-boundary remediation**: Docker Hub publication is now a secret-free offline operator process; the GitHub notice workflow has no tag trigger, dispatch input, registry login, or image push. Production Compose requires release-register image index digests and an explicit release version, and fails closed through the host-aware image preflight (linux/amd64 primary, linux/arm64 alternative). The installer now creates every missing release-root parent component with explicit root ownership and mode `0750`, with behavioral harness coverage. GitHub Actions billing/quota remains an external operator action and is not represented as green CI evidence.

- **DEVOPS-004-R5 installer gate remediation**: signed release publication moved to a controlled offline operator process; repository workflows never receive a release signing secret or publish from a tag-controlled workflow ref. Release tags must be annotated and GPG-signed by a pinned operator fingerprint, and `tests/ci/build-release.sh` hard-fails on tag, minisign-key, or canonical-manifest mismatch. The beta.5 canonical manifest binds path, file type, normalized mode, and content SHA-256; extraction and promotion apply an explicit docker-group-readable mode allowlist. The uninstaller rejects both release-root equality and descendants for state-directory backups and verifies the complete root-owned, symlink-free parent chain.

- **DEVOPS-004-R3 installer gate remediation**: release mode now downloads private GitHub Release assets with `GITHUB_TOKEN`, verifies an embedded minisign public key and complete SHA-256 manifest before safe tar extraction, rejects unsafe paths/links/devices, and promotes the bundle into a root-owned `/opt/sealforge/releases/<artifact-sha256>` root. Local mode requires a clean checkout, expected full commit, and the SealForge origin identity. State is root-owned 0644 metadata; hotplug installer/helper digests are checked before privileged execution; Compose-down verification is label-scoped and fail-closed. Added deterministic signed-release generation, release publishing workflow, effective Compose dotenv round-trip coverage, linked-worktree coverage, and USB advisory/hardening rc matrices.

### Changed
- **Installer/uninstaller hardening**: signed-manifest verification, safe extraction, immutable root-owned release directories, explicit clean local commit pins, label-scoped container/volume removal, protected environment backups, and fail-closed teardown verification. Token configuration is never collected or written to ENV.

### Removed
- **Windows support claims (DEVOPS-003)**: SealForge is now documented as
  Linux-only — runs on the Linux Docker Engine (x86_64 or arm64; the worker
  image and any user-supplied PKCS#11 module must match the host
  architecture; USB hotplug requires host systemd + udev). Removed Windows
  Docker Desktop / WSL 2 / usbipd-win sections from README.md,
  docs/deployment-docker-compose.md, docs/development.md,
  docs/physical-token-smoke-test.md, and docs/security-model.md; deleted the
  PowerShell wrapper `tests/ci/smoke-test-physical-token.ps1`; simplified the
  `docker-compose.usb.yml` header comments. Docs/scripts only — no code
  changes.

### Added
- **Terminal TUI installer/manager (`sealforge-tui.sh`)**: whiptail/dialog/plain step-by-step install, reconfigure, status/logs, setup-code display, TLS restart, deployment-file sync, and uninstall (keep, database-only or all data) over SSH. Exposes all 16 deployment env inputs, local source build or digest-pinned Docker Hub source, and the base/prod/USB Compose overlay selection. Includes `--dry-run`, `--self-test`, and a non-destructive CI contract harness; `install.sh`/`uninstall.sh` remain the trust-anchored signed-release path.
- **Host-aware production platform preflight**: the image preflight accepts `linux/amd64` (primary) and `linux/arm64` (alternative) hosts and manifests instead of requiring arm64, and fails closed when the selected manifest does not publish the host platform. The current protected register still records arm64 manifests only, so amd64 production stays blocked until an amd64 manifest is published and registered.
- **Installer + uninstaller**: download, verify, then execute; Linux/Docker/Compose/architecture preflight, optional USB hotplug setup, health verification, protected environment backup and explicit data-removal flags. No token/module/slot/certificate/PIN runtime ENV prompts.
- **USB token hotplug tests**: 12 new tests covering TokenSlotsResponse serialization backward compatibility (old JSON without `pcscDiagnostic` deserializes, null is omitted, only defined enum values are emitted), PC/SC diagnostic behavior through the scanner pipeline (SocketMissing/Reachable/ConnectionFailed/NotConfigured), and bUnit wizard guidance rendering (docker-compose.usb.yml requirement, pcscd-down messaging, zero-token slot guidance, no raw enum/path leakage). New CI scripts: `tests/ci/verify-hotplug-contracts.sh` (bash syntax, udev rule structure, systemd unit structure, helper behavioral tests with fake docker shim, installer checks, Dockerfile assertion — 24 checks) and `tests/ci/verify-pcscd-version.sh` (runtime pcsc-lite version assertion, skips when Docker is unavailable).
- **Hotplug deployment documentation**: `docs/deployment-docker-compose.md` — replaced plain Compose restart guidance with the bounded direct pcscd container restart, documented the udev/systemd installation procedure (installer, artifacts, ownership/modes, verification, uninstall/rollback), retained the pcsc-lite 2.4.1+ pin, documented the docker-compose.usb.yml requirement, and clarified the `--no-deps`/direct-container restart rule.
- **PIN and pcscd restart semantics**: `docs/pin-file-guide.md` — new section covering idle vs active-session pcscd restart behavior, ephemeral vs persistent worker-key restart behavior, and correct container restart ordering (`--no-deps` over plain Compose restart).
- **Security model hotplug trust boundary**: `docs/security-model.md` — new section documenting the host-root udev→systemd→Docker trust boundary, physical spoofed-CCID device DoS threat (class-match as functional filter, not authorization), serialization/rate-limiting/lock/timeout controls, and the statement that worker and Web containers never receive USB, Docker, or udev access.

### Changed
- **Transport-agnostic no-token guidance copy (UI-017)**: Relaxed USB-centric UX text in the Tokens page generic fallback messages and Hardware Token Status Card to mention both USB/reader and vendor PKCS#11 module configuration paths. The wizard no-token guidance no longer blames "USB" exclusively — it now guides users to check the token reader connection and PKCS#11 module configuration regardless of transport. Diagnostic-driven messages (pcscd NotConfigured, SocketMissing, ConnectionFailed, Reachable) are unchanged. Copy-only change; no flow, logic, or new UI elements.
- **Doc refresh — removed Detect wizard/hotplug flow references (DEVOPS-005)**: Updated stale product-behavior docs to match the current Add Token wizard (Scan & Select → PIN → Verify & Save, automatic token scanning while the wizard is open, no manual Detect step). `docs/api.md` admin-page table and `docs/tokens-page-design.md` (Turkish internal design reference, flow facts only) updated; the `/admin/health` page auto-refresh interval is now documented as 25s (`TokenPollingIntervals.TokensHealthRefreshInterval`), and `docs/operations.md` health page auto-refresh corrected from 30s to 25s. Docs only — no code or test changes.
- **Admin token discovery auto-refresh**: The Add Token wizard now continuously polls the worker token-slots endpoint every 3 seconds, removes the manual Detect action, shows a non-blocking scan status/last-scan timestamp, and keeps the select → PIN → save flow intact. The Tokens page, Health page, and hardware-token status card refresh changed state every 25 seconds using page-scoped timers; unchanged semantic payloads do not trigger renders.
- **PC/SC hotplug post-action verification**: The host helper now performs a bounded, active PC/SC child probe after a successful direct pcscd restart, retries verification at most twice within the 15-second systemd start budget, suppresses Docker output, and emits only the stable `SEALFORGE_HOTPLUG_RESULT=verified|failed|timeout` result code.
- **PC/SC reachability isolation**: The native context probe now runs in a bounded, killable child process with enum-only stdout. Parent timeout/cancellation kills the process tree, preventing an unresponsive daemon from leaking blocked threads in the long-lived worker.
- **PC/SC reachability diagnostic**: Token scans now establish and release an active system PC/SC context when the configured socket exists. PKCS#11 module-load success is no longer treated as daemon reachability, so stale sockets report connection failure instead of reachable.
- **Token health**: current structured module/token/readiness states are required. Unknown worker metadata is unavailable, not healthy; no global certificate-match status or fabricated token failures.
- **PIN warnings**: availability and re-entry warnings are tied to the real persisted physical token registration, not a selected certificate.
- **OpenSC discovery**: bundled module discovery remains available. Vendor module lists and the selected physical module/slot come only from UI + PostgreSQL; discovery never creates a default signing certificate.
- **Admin Tokens polish**: Simplified header and empty-state copy, single persistent Add Token button in the page header (removed the duplicate from the empty-state card), and the Add Token wizard now opens as a modal overlay (MudOverlay) instead of an inline page section.
- **Admin Tokens redesign**: The configured token now renders as a Users-style non-dense table; Details opens a MudOverlay with General, Key access, and Actions tabs while preserving MFA gates, encrypted PIN provisioning, re-enable auditing, selection removal, and worker PIN zeroization.
- **Admin Tokens bUnit tests**: Added 6 new bUnit contract tests for the redesigned table + modal tabs (table row, empty state, Details modal, Key access locked states, Actions two-step remove, PIN/Key access chip status precedence). Existing wizard, health card, and worker program tests unchanged.
- **Test suite cleanup Phase 1+2**: Removed ~23 archaeology tests and merged ~10 redundant tests into 3 consolidated tests. Runtime behavior unchanged.
- **Test suite cleanup Phase 4**: Refactored ~34 compose/Dockerfile/doc string-scan tests to structured parsing (YAML deserialization via YamlDotNet for compose files, structural Dockerfile ARG extraction, markdown section parsing for doc tests). Removed manual line-scanning helpers (`GetWebSection`, `GetProdWebSection`). All assertions preserved; probe method changed from raw `string.Contains` to type-safe structural queries.
- **Test suite cleanup Phase 3**: Replaced the targeted UI source scans in layout, hardware-token, admin-management, and admin-jobs contract tests with bUnit render and interaction coverage. Shared MudBlazor/auth/database test doubles now exercise rendered navigation, wizard, dialog, form, and authorization behavior; critical endpoint and routing guards remain intentionally structural.

### Added
- **USB token hotplug rescan**: pcsc-lite 2.4.1+ is source-built into the worker image; a root-owned udev-to-systemd helper performs a bounded direct restart of the exact running pcscd sidecar without restarting the signing worker, and the token-slots response reports a coarse PC/SC reachability diagnostic.
- **Add Token wizard PC/SC guidance**: zero-token scans now explain USB override/socket deployment, pcscd connection failures, or the absence of a usable slot/certificate without exposing diagnostic internals.
- **Add Token wizard**: Scan & Select → PIN → Verify & Save in a modal. PinRequired and zero-public-certificate discovery can reach encrypted provisioning; authenticated inventory is read only after PIN provisioning.
- **Encrypted PIN store**: browser WebCrypto AES-256-GCM/RSA-OAEP encryption, Worker-only owner-readable stored envelope/key and short-lived zeroized tmpfs leases. No plaintext file or development fallback.
- **PIN lifecycle + admin approval**: `token.pin_persist` runtime toggle (default off — per-restart key), `awaiting-admin-approval` job state, persisted PKCS#8 key with 0400 mode + atomic write + zeroize.
- **Admin Tokens screen**: relational physical token registration and complete certificate inventory; one active token in V1, no default certificate, no ENV override.
- **Multi-lib PKCS#11 token scan**: `/api/v1/token-slots` endpoint with child-process isolation, per-token source lib, serial→label dedupe, loaded-lib inventory.
- **Runtime configuration service**: bounded `RuntimeConfigurationDefaults` catalog + Admin Settings page (`/admin/settings`) for Retention & Session Security thresholds with recommended defaults.
- **Internal API shared-secret auth**: automatically provisioned shared secret on every Worker path except exact /health, fail-closed on absence/mismatch, bridge-only deployment.
- **Compose fail-closed secrets**: production compose aborts on missing `POSTGRES_USER`/`POSTGRES_PASSWORD`/`WORKER_DB_PASSWORD`.
- **Lease startup sweep + cleanup telemetry**: stale lease sweep at worker startup; no silent failures.
- **Automatic secret provisioning**: one-shot `sealforge-secret-init` service generates `INTERNAL_API_SECRET` and the SecretProtector key into the `app-secrets` named volume on first start — no host `secrets/` directory, no `openssl`/`chmod` steps (idempotent; existing secrets never replaced). Web and worker read them via `AddKeyPerFile` (`/run/sealforge-secrets`).
- **Plaintext PIN path removed**: encrypted browser provisioning is the only dev/production path; raw-secret compatibility DTOs/adapters are removed. Physical smoke uses the deployed permission-authorized API and an owner-only API-key file, never a direct PIN/Jsign bypass.

### Changed
- **Config surface cleanup**: `JSIGN_PATH` config removed — jsign path hardcoded in the worker image (`/usr/local/bin/jsign`); `pkcs11ModulePath` and timestamp URL shown read-only in health.
- **UI-only signing configuration**: module/slot/certificate/timestamp selectors and runtime policy ENV overrides removed; all UI-managed settings come only from PostgreSQL.
- **Jsign 7.5** bundled in the worker image (was 6.0), pinned with SHA-256.
- **Worker runs by default** in the base compose stack; only the physical-USB `pcscd` sidecar is profile-gated (`usb`).

### Security
- **Centralized `AuditEvent` for token/key re-enable**: Token/key re-enable actions now create a sanitized, centralized `AuditEvent` with category `TokenReEnable`. Audit data includes admin user ID, key instance ID, and MFA freshness status — no sensitive data (PIN, PKCS#11 path, Jsign command line, private key material) is stored.
- **Token/key re-enable requires fresh MFA**: Re-enable is gated behind MFA freshness verification (5-minute window per `AuthConstants.HighRiskActionMfaFreshnessWindow`).
- **SWAP_DETECTED health warning**: worker reads `/proc/swaps` on each status poll; host swap triggers an advisory health warning. Worker container swap blocked via `mem_limit` = `memswap_limit`.
- **Security review hardening**: fallback fail-closed, 400s on invalid input, file modes, DOM cleanup, legacy DTO removal, health fail-open fixes.

### Documentation
- **Admin recovery docs hash wording corrected**: `docs/operations.md` no longer claims raw SHA-256 for password reset code hashing. The docs now correctly reference ASP.NET Core `PasswordHasher` (cryptographic hash with per-entry salt).
- **Known V1 limitations** centralized in `README.md`.
- **Documentation index**: README links to CHANGELOG, the encrypted PIN lifecycle guide, and the CA trust-store guide.
- **Quick Start**: automatic secret bootstrap, UI-only runtime settings, authenticated all-certificate inventory, explicit permissions and incompatible-installation upgrade instructions.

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
