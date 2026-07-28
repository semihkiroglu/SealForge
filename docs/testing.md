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
| Yes | Full verification can run. All 1127+ tests pass. |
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

The baseline warning count is **two**. Pre-existing warnings are documented
below:

| Warning | Status | Resolution |
|---------|--------|-----------|
| NU1903 (SQLitePCLRaw 2.1.11) | Removed in bridge2/021 | SQLite package removed |
| CS0105 (duplicate using) | Pre-existing | Duplicate `using` in `Program.cs` — cosmetic, no impact |
| CS8794 (always-match pattern) | Pre-existing | Pattern always matches in `SoftHsmSigningToolTests` — cosmetic |

Currently: **2 warnings, 0 errors** on clean build.

## Generated Output Directories

`graphify-out/` and `src/graphify-out/` are generated code-analysis output
directories. They are excluded from validation via `.graphifyignore` and must
not be treated as alarming by test or CI pipelines.

## Docker Hub Publish

Docker images are published via `.github/workflows/docker-hub-publish.yml`.

Publish triggers:
- `workflow_dispatch` (manual via GitHub UI/CLI)
- `push tags v*.*.*` (version tags)

The publish job depends on test success via `needs: test` — images are not
pushed unless full tests pass.

Required secrets:
- `DOCKERHUB_USERNAME`
- `DOCKERHUB_TOKEN`

Secrets are scoped only to the publish job — no other workflow has access.

## CI Status

Full test validation runs via `.github/workflows/test.yml`:
- **Name:** `Test (full Docker-backed validation)` — use this as a required
  status check in branch protection rules.
- **Triggers:** `push`, `pull_request`, and `workflow_call` (reused by
  publish).

Docker Hub publish (`.github/workflows/docker-hub-publish.yml`) **depends on
test success** via `needs: test`. Images are not pushed unless full tests pass.
