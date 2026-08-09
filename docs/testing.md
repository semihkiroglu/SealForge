# SealForge Testing

## Full Verification

Full verification validates all database, integration, API, and audit behavior against
a real PostgreSQL database. It is the **only release-grade validation**.

```bash
# Prerequisites: Docker (for PostgreSQL Testcontainers)
dotnet restore
dotnet build
dotnet test
```

**Docker is required for full verification.** PostgreSQL Testcontainers start a
`postgres:16-alpine` container per test collection.

Without Docker, the PostgreSQL-backed tests fail. This is intentional — full
verification without Docker is NOT VALID and must not be silently treated as
success.

## Docker Availability Policy

| Docker available | Meaning |
|-----------------|---------|
| Yes | Full verification can run. All ~1430 tests pass (1428 on main, 1430 with the wizard UI tests). |
| No | Full verification is NOT VERIFIED. Developers may run unit-only subsets, but this is not release-grade. |

CI is not required for local full verification — local Docker is sufficient.
Testcontainers reuse the local Docker daemon; no remote runner is needed during
local development.

## Unit-Only Runs

Developers may run explicit test subsets without Docker for rapid iteration.
These runs are convenience shortcuts only — **not release validation**.

```bash
# Skip container-backed tests (requires trait/category — not yet implemented)
dotnet test --filter "Category!=RequiresDocker"
```

> Unit-only runs are supported but do not exercise PostgreSQL behavior,
> migration compatibility, audit/access event persistence, or
> integration-test API flows. Full verification requires Docker.

## Database Fixtures

| Fixture | Backend | Requires Docker | Tests |
|---------|---------|----------------|-------|
| PostgreSQL Testcontainers | postgres:16-alpine | Yes | PostgreSqlPersistenceTests (6), ApiIntegrationTests (27) |
| EF Core InMemory | In-memory | No | Domain/unit tests |

**SQLite is no longer used** as a test fixture. It was removed in `bridge2/021`.
All DB-behavior tests (audit persistence, signing job state, API key
persistence, artifact retention, password reset codes, access events) run
against PostgreSQL.

## Test Project Structure

```
tests/SealForge.Tests/
├── ApiIntegrationTests.cs          # REST API integration (PostgreSQL req.)
├── PostgreSqlPersistenceTests.cs   # Entity persistence (PostgreSQL req.)
├── PostgreSqlFixture.cs            # Shared container fixture
├── SecurityAuthTests.cs            # Auth/MFA/audit tests
├── AsyncJobApiAndOrchestrationTests.cs  # Job queue/retention tests
├── HealthEndpointIntegrationTests.cs    # GET /health (stubbed deps)
├── AdminManagementTests.cs             # User/signing domain + auth
├── AdminRateLimitEndpointsTests.cs     # Admin rate-limit endpoints
├── InitialSetupRestoreEndpointTests.cs # Setup restore endpoint
├── DeploymentAndDocsTests.cs           # Compose, CI, and doc integrity
├── WorkerRegistrationAndJsignSafeguardsTests.cs  # Worker safeguards
└── ...
```

## Expected Warnings

The baseline warning count is **zero** — a clean build must report `0 Warning(s)`.

| Warning | Status | Resolution |
|---------|--------|-----------|
| NU1903 (SQLitePCLRaw 2.1.11) | Removed in bridge2/021 | SQLite package removed |
| CS0105 (duplicate using) | Fixed | Duplicate `using` removed |
| CS8794 (always-match pattern) | Fixed | Pattern fixed in `SoftHsmSigningToolTests` |

Currently: **0 warnings, 0 errors** on clean build.

## Generated Output Directories

`graphify-out/` and `src/graphify-out/` are generated code-analysis output
directories. They are excluded from validation via `.graphifyignore` and must
not be treated as alarming by test or CI pipelines.

## Docker Hub image publication

Docker Hub publication is intentionally **offline and operator-controlled**.
`.github/workflows/docker-hub-publish.yml` is a secret-free notice workflow
only: it has no tag trigger, no dispatch inputs, no registry login, and no image
build/push step. The full test workflow accepts push events only on `main`, so
tag pushes cannot select its workflow ref. This prevents a tag-controlled
workflow ref or shell input from reaching registry credentials.

The operator builds and pushes images from a separately controlled machine after
local verification, records the exact image index digests and platform set in
the protected release register, and runs
`deploy/scripts/verify-production-images.sh` before production Compose. The
current beta.5 register supports linux/arm64 only. GitHub Actions billing or
quota status is not treated as local verification evidence; remote run
failures must be reported honestly until the operator restores the service.

## CI Status

Full test validation runs via `.github/workflows/test.yml`:
- **Name:** `Test (full Docker-backed validation)` — use this as a required
  status check in branch protection rules.
- **Triggers:** `push` on `main` only, `pull_request`, and `workflow_call`.

The image publication notice workflow is not a release gate and does not receive
Docker Hub secrets.
