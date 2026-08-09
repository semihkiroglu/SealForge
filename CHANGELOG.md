# Changelog

## Unreleased

### Fixed
- **Absolute-session warning dialog is now dismissible (user-mandated)**: the last-5-minutes "Session expires in" dialog no longer traps the user — a "Dismiss" button closes it once per session so the remaining minutes stay usable, while the absolute deadline is NOT extended and the automatic sign-out at 00:00 still runs (dismissed warnings never re-open; the idle warning keeps its own schedule). Dialog text tightened to two lines: "Session expires in MM:SS" + "Security limit — you will be signed out automatically".
- **Add Token wizard messages moved into steps (user-mandated)**: the wizard-level alert at the top of the dialog is removed — scan/inventory messages render only inside the Scan & Select step (as the message, the token table, or the no-token guidance) and save/MFA errors render inside the Verify & Save step, so the same warning no longer appears twice.
- **Add Token wizard decluttered (user-mandated)**: removed the physical-connection checklist box, the PKCS#11 module status/warning alerts, and the loaded-library inventory box from the Scan & Select step — module details belong on the Health page (PKCS#11 modules card). The only module-related display left is the detected-token table, which now shows the module file name instead of the full path. The wizard is now just the scan status, the token list, or the no-token guidance.
- **Token wizard reliability under hardware contention**: the worker status probe no longer loads the PKCS#11 module in-process — native calls moved to an isolated killable child process (`--pkcs11-status-child`, 5s budget) with a serialization gate, matching the existing slot-scan isolation so a busy token (signing job, pcscd restart) cannot block worker request threads and cause periodic "token inventory is unavailable" / module warnings in the Add Token wizard. The slot-scan child timeout is aligned (15s → 5s) and the web-side worker timeout default raised to 15s. The wizard now keeps the last known token inventory on transient failures (stale-while-revalidate) instead of clearing the token list. The status probe also resolves the module path consistently with the scanner (default OpenSC fallback), fixing a false "module missing" report when no explicit `PKCS11_MODULE` is configured.

### Security / Deployment
- **DEVOPS-004-R6 Docker Hub trust-boundary remediation**: Docker Hub publication is now a secret-free offline operator process; the GitHub notice workflow has no tag trigger, dispatch input, registry login, or image push. Production Compose requires release-register image index digests, defaults to `v1.0.0-beta.5`, and fails closed through the authenticated arm64-only image preflight. The installer now creates every missing release-root parent component with explicit root ownership and mode `0750`, with behavioral harness coverage. GitHub Actions billing/quota remains an external operator action and is not represented as green CI evidence.

- **DEVOPS-004-R5 installer gate remediation**: signed release publication moved to a controlled offline operator process; repository workflows never receive a release signing secret or publish from a tag-controlled workflow ref. Release tags must be annotated and GPG-signed by a pinned operator fingerprint, and `tests/ci/build-release.sh` hard-fails on tag, minisign-key, or canonical-manifest mismatch. The beta.5 canonical manifest binds path, file type, normalized mode, and content SHA-256; extraction and promotion apply an explicit docker-group-readable mode allowlist. The uninstaller rejects both release-root equality and descendants for state-directory backups and verifies the complete root-owned, symlink-free parent chain.

- **DEVOPS-004-R3 installer gate remediation**: release mode now downloads private GitHub Release assets with `GITHUB_TOKEN`, verifies an embedded minisign public key and complete SHA-256 manifest before safe tar extraction, rejects unsafe paths/links/devices, and promotes the bundle into a root-owned `/opt/sealforge/releases/<artifact-sha256>` root. Local mode requires a clean checkout, expected full commit, and the SealForge origin identity. State is root-owned 0644 metadata; hotplug installer/helper digests are checked before privileged execution; Compose-down verification is label-scoped and fail-closed. Added deterministic signed-release generation, release publishing workflow, effective Compose dotenv round-trip coverage, linked-worktree coverage, and USB advisory/hardening rc matrices.

### Changed
- **installer/uninstaller security hardening (DEVOPS-004-R1)**: Fixed all 8 findings from SEC-005 security gate review. **CRITICAL** — removed CWD-based bootstrap trust: the installer now downloads a version-pinned, SHA-256-manifest-verified release bundle into a `mktemp` staging directory (`--local` flag for local checkout with dirty-tree fail-closed check). Docker Compose uses `--project-directory` with a pinned project name (`sealforge`) that is persisted to `/etc/sealforge/install-state`. **HIGH** — replaced sed-based env updater with a safe `safe_env_write` function using temp file + atomic rename under `umask 077`, with field-based validation (thumbprint=40 hex, slot=numeric, all fields reject control characters). Fixed three functional bugs: rerun now updates both commented and active keys, `PKCS11_EXTRA_LIBS` line added to `.env.example`, duplicate `PKCS11_MODULE` lines now deduplicated. **HIGH** — uninstaller volume selection now uses Docker Compose project labels (`com.docker.compose.project` + `com.docker.compose.volume`) instead of unanchored name regex; `--remove-all-data` for full destruction, `--remove-data` for pgdata only; report based on actual deleted volume list. **HIGH** — implemented LOW tier artifact verification: pinned tarball + SHA-256 manifest; MEDIUM tier (minisign/cosign signature check) is structured as a drop-in via the `VERIFY_SIGNATURE` hook. **MEDIUM** — replaced curl|bash one-command flow with download-verify-then-run in README; interactive input uses `/dev/tty` with explicit no-TTY error; CI job expanded with env-updater safety, volume label-scoping, empty-dir, and README contract tests. **MEDIUM** — `.env` and `.env.bak` now use `umask 077` + `install -m 0600`; existing group/other-readable `.env` triggers a warning; `--remove-env-bak` flag for explicit `.env.bak` removal; removal report lists all remaining host surfaces (images, build cache, checkout, etc.). **MEDIUM** — health check now fail-closed with `curl -kfsS` + verified expected response; `--allow-unhealthy` to bypass; USB smoke test distinguishes hardening contract violations (FATAL) from missing token (advisory). **MEDIUM** — README OpenSC section no longer suggests an explicit `PKCS11_MODULE` path; single contract: leave unset for default OpenSC, set only for vendor module override.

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
- **curl|bash installer + uninstaller (DEVOPS-004)**: `install.sh` and `uninstall.sh` at repo root — single-command deployment and teardown. The installer runs preflight checks (Docker Engine, compose v2.24.4+, Linux host, arch), copies `.env.example` → `.env`, asks interactive prompts (USB hotplug chain yes/no, optional env-based token config), starts Docker Compose with or without the USB override, installs the udev/systemd hotplug chain when USB is selected, and verifies health. The uninstaller stops containers, optionally removes the DB volume, tears down the hotplug chain, and backs up `.env` → `.env.bak`. Both scripts support `--dry-run` and `--yes` (non-interactive). PIN is never collected; `INTERNAL_API_SECRET` is never exposed. CI gate: installer dry-run + bash syntax check job added to `.github/workflows/test.yml`.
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
- **Token-state health warnings gated on token selection**: Health no longer emits "not configured" / "not detected" / module warnings (TOKEN_NOT_CONFIGURED, TOKEN_NOT_DETECTED, TOKEN_STATUS_UNAVAILABLE, PKCS11_MODULE_MISSING_UNLOADABLE) while no signing token is selected — without a certificate the system is intentionally not signing, so those were misleading noise. The "Certificate thumbprint is not configured." warning block was removed entirely; the same warnings still appear the moment a token is configured (e.g. token selected but device unplugged, or module broken on the worker side).
- **PIN warnings gated on token configuration**: Health warnings and the hardware-token card no longer show "PIN required — re-enter" / "PIN zeroized" style states while no token is configured (no selected certificate) — PIN state is meaningless without a signing path and was misleading after token removal. PIN warnings now only appear when a token is actually selected.
- **OpenSC default module**: The worker now resolves the PKCS#11 module path with the OpenSC library bundled in the worker image as the default (`Pkcs11TokenSlotScanner.ResolveConfiguredModulePath` — x86_64/aarch64/usr-lib layouts). `PKCS11_MODULE` is only an optional vendor override; probe, key-access provider, and Jsign signing no longer report "module not configured" when no path is set. UI/health copy updated accordingly (no more "set PKCS11_MODULE" guidance; "PKCS#11 module is unavailable" only when no OpenSC library exists).
- **Admin Tokens polish**: Simplified header and empty-state copy, single persistent Add Token button in the page header (removed the duplicate from the empty-state card), and the Add Token wizard now opens as a modal overlay (MudOverlay) instead of an inline page section.
- **Admin Tokens redesign**: The configured token now renders as a Users-style non-dense table; Details opens a MudOverlay with General, Key access, and Actions tabs while preserving MFA gates, encrypted PIN provisioning, re-enable auditing, selection removal, and worker PIN zeroization.
- **Admin Tokens bUnit tests**: Added 6 new bUnit contract tests for the redesigned table + modal tabs (table row, empty state, Details modal, Key access locked states, Actions two-step remove, PIN/Key access chip status precedence). Existing wizard, health card, and worker program tests unchanged.
- **Test suite cleanup Phase 1+2**: Removed ~23 archaeology tests and merged ~10 redundant tests into 3 consolidated tests per audit report `docs/test-audit-report.md`. Net test count ~1415 (was ~1438). No behavioral impact.
- **Test suite cleanup Phase 4**: Refactored ~34 compose/Dockerfile/doc string-scan tests to structured parsing (YAML deserialization via YamlDotNet for compose files, structural Dockerfile ARG extraction, markdown section parsing for doc tests). Removed manual line-scanning helpers (`GetWebSection`, `GetProdWebSection`). All assertions preserved; probe method changed from raw `string.Contains` to type-safe structural queries.
- **Test suite cleanup Phase 3**: Replaced the targeted UI source scans in layout, hardware-token, admin-management, and admin-jobs contract tests with bUnit render and interaction coverage. Shared MudBlazor/auth/database test doubles now exercise rendered navigation, wizard, dialog, form, and authorization behavior; critical endpoint and routing guards remain intentionally structural.

### Added
- **USB token hotplug rescan**: pcsc-lite 2.4.1+ is source-built into the worker image; a root-owned udev-to-systemd helper performs a bounded direct restart of the exact running pcscd sidecar without restarting the signing worker, and the token-slots response reports a coarse PC/SC reachability diagnostic.
- **Add Token wizard PC/SC guidance**: zero-token scans now explain USB override/socket deployment, pcscd connection failures, or the absence of a usable slot/certificate without exposing diagnostic internals.
- **Add Token wizard**: Admin → Tokens now offers a 5-step MudStepper wizard (Connect → Detect → Select → PIN → Verify & Save). The Add Token button is always visible; V1's single-token limit is enforced at button level (disabled with tooltip when a token is selected). Token detection uses the live `/api/v1/token-slots` scan with per-token source library.
- **Encrypted PIN store**: The token PIN is encrypted in the browser (WebCrypto AES-256-GCM + RSA-OAEP-SHA256 with the worker's RSA-2048 public key) and stored as an encrypted blob on the worker `pin-store` volume. The worker materializes a short-lived owner-only lease under `/dev/shm/sealforge-leases` (tmpfs, zeroized on disposal). Legacy plaintext PIN files require the explicit `docker-compose.dev.yml` dev override.
- **PIN lifecycle + admin approval**: `token.pin_persist` runtime toggle (default off — per-restart key), `awaiting-admin-approval` job state, persisted PKCS#8 key with 0400 mode + atomic write + zeroize.
- **Admin Tokens screen**: operable token list, selection persisted to `runtime_config` (`WorkerTokenConfigurationResolver`: env > runtime_config), single-token UI constraint.
- **Multi-lib PKCS#11 token scan**: `/api/v1/token-slots` endpoint with child-process isolation, per-token source lib, serial→label dedupe, loaded-lib inventory.
- **Runtime configuration service**: bounded `RuntimeConfigurationDefaults` catalog + Admin Settings page (`/admin/settings`) for Retention & Session Security thresholds with recommended defaults.
- **Internal API shared-secret auth**: Web→worker status/PIN API authenticated with `INTERNAL_API_SECRET` (fail-closed `${VAR:?}` in compose; worker middleware returns 401 on mismatch). Bridge-only deployment invariant.
- **Compose fail-closed secrets**: production compose aborts on missing `POSTGRES_USER`/`POSTGRES_PASSWORD`/`WORKER_DB_PASSWORD`.
- **Lease startup sweep + cleanup telemetry**: stale lease sweep at worker startup; no silent failures.
- **Automatic secret provisioning**: one-shot `sealforge-secret-init` service generates `INTERNAL_API_SECRET` and the SecretProtector key into the `app-secrets` named volume on first start — no host `secrets/` directory, no `openssl`/`chmod` steps (idempotent; existing secrets never replaced). Web and worker read them via `AddKeyPerFile` (`/run/sealforge-secrets`).
- **Plaintext PIN file flow removed**: the legacy `token_pin` file, its `secrets/` bind mount, `docker-compose.dev.yml`, `Worker__AllowLegacyPinSecretFallback`, `Worker__PinSecretFilePath`, `PIN_FILE`, `SECRETS_DIR`, and the `PlainFileSecretProvider`/`LegacyFileSecretLeaseProvider`/`FallbackSecretFileLeaseProvider` adapters were deleted. The browser-encrypted PIN blob (Admin Tokens UI → `pin-store` volume → short-lived `/dev/shm` lease) is now the single PIN path in dev and production alike. Physical-token smoke test takes the PIN via `SMOKE_PIN` env into a transient tmpfs lease, never a disk file.

### Changed
- **Config surface cleanup**: `JSIGN_PATH` config removed — jsign path hardcoded in the worker image (`/usr/local/bin/jsign`); `pkcs11ModulePath` and timestamp URL shown read-only in health.
- **`WORKER_CERT_THUMBPRINT` is now optional** — token selection happens in the Admin UI; the thumbprint only pins the certificate when set.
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
- **CHANGELOG, PIN File Guide, and Trust Store Guide** added to README documentation index.
- **Quick Start now documents the required `INTERNAL_API_SECRET`** and the SoftHSM local-dev path (`docker-compose.dev.yml`); production PIN flow (encrypted blob) clarified across README, deployment, development, security-model, and operations guides.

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
