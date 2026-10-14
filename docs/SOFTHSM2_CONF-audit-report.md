# SOFTHSM2_CONF Audit Report
## SealForge Test Suite — Process-Wide Environment Variable Analysis

> **Historical archive — not a description of the current tree.** Inventories,
> line references, race assessments, recommendations, and the checklist belong
> to the static analysis of 2026-07-31.
>
> **Generated:** 2026-07-31 (worker-2, task `t_916a2475`)
> **Scope:** Entire SealForge repository (`/home/ubuntu/Projects/SealForge`)
> **Goal:** Identify mutations/dependencies on `SOFTHSM2_CONF`, document fixture
> lifecycles, flag race windows, and recommend isolation points.
> **Document commit:** `182778477e626e2df1310c28b2616cf33cf4c6ea`

## Reconciliation snapshot (2026-10-14)

- **R1 is no longer current.** `tests/SealForge.Tests/SoftHsmSigningTool.cs`,
  `tests/SealForge.Tests/SoftHsmSigningToolTests.cs`, and
  `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` were removed on
  this branch in `38de517`; the targeted `IsAvailable()` finding no longer
  exists. The remove-or-parameterize recommendation was resolved by removal.
- **Subprocess calls still receive target-specific environment values.** Each
  process receives explicit `SOFTHSM2_CONF` through `ProcessStartInfo.Environment`
  or an environment dictionary. Examples are `SoftHsmTokenFixture`,
  `SoftHsmSigningE2ETests`, `SoftHsmTokenSigningTests`, `SoftHsmPkcs11TestToken`,
  `AuthenticatedTokenInventoryTests`, `Pkcs11ExactTargetValidationTests`, and
  `Pkcs11StatusProbeIntegrationTests` under `tests/SealForge.Tests`.
- **In-process native tests intentionally use a serialized, restored global
  environment scope.** `SoftHsmPkcs11TestToken` sets managed
  `Environment.SetEnvironmentVariable` and native `setenv`, because libsofthsm2
  reads configuration with `getenv()` during `C_Initialize`. `DisposeAsync`
  restores the previous value. Its owning xUnit collection is `SoftHsmColl`
  (`[CollectionDefinition(nameof(SoftHsmColl), DisableParallelization = true)]`);
  consumers use `[Collection("SoftHsmColl")]`. A blanket claim that all global
  mutations were eliminated does not describe the current source.
- **Skips are explicit.** `SoftHsmE2EFactAttribute` reports a reasoned `SKIP`
  when E2E prerequisites are absent, not a silent pass without signing.
- Script-local exports and CI setup remain: `tests/ci/smoke-test-softhsm.sh`
  exports in its shell; `.github/workflows/test.yml` evaluates `setup.sh` output.
- [testing.md](testing.md) defines current verification. Current totals are read
  from actual runs, so the obsolete blanket total/PASS claim has been removed.

The remaining sections preserve the 2026-07-31 historical record. File/line
inventories refer to that revision; recommendations and the checklist are not
current blockers or an implementation plan. In particular, the historical
process-wide-mutation and outstanding-R1 statements below are superseded by
this reconciliation snapshot.

---

## 1. Executive Summary

The test suite has been successfully refactored to eliminate process-wide `SOFTHSM2_CONF` mutations. All fixtures now pass the config path to each subprocess via `ProcessStartInfo.Environment` — the correct isolation pattern for parallel xUnit execution.

**One real issue remains:** `SoftHsmSigningTool.IsAvailable()` reads the *process-wide* environment variable. In the current paradigm (where nobody sets it), it always returns `false` — making itself effectively dead. This needs to either be removed or changed to accept an explicit config path parameter.

**No new production code changes are needed.** The recommendations below are targeted and low-risk.

---

## 2. SOFTHSM2_CONF Reference Inventory

### 2.1 Process-Wide ENV READ (⚠️ ISSUE)

| # | File | Line | Code | Risk |
|---|------|------|------|------|
| R1 | `tests/SealForge.Tests/SoftHsmSigningTool.cs` | 98 | `Environment.GetEnvironmentVariable("SOFTHSM2_CONF")` | HIGH — reads process-wide state in `IsAvailable()`. Always returns `false` in current paradigm (nobody sets it). |

### 2.2 Per-Subprocess ENV SET (SAFE)

| # | File | Line | Code | Pattern |
|---|------|------|------|---------|
| S1 | `tests/SealForge.Tests/SoftHsmTokenFixture.cs` | 85 | `psi.Environment["SOFTHSM2_CONF"] = SofthsmConf` | Per-subprocess in `DetectSlotAsync()` |
| S2 | `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs` | 222 | `env["SOFTHSM2_CONF"] = _softhsmConf` | Per-subprocess in `RunJsignAsync()` |
| S3 | `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs` | 335 | `env["SOFTHSM2_CONF"] = _softhsmConf` | Per-subprocess in `DetectSoftHsmSlot()` |
| S4 | `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` | 31 | `startInfo.Environment["SOFTHSM2_CONF"] = token.ConfigurationPath` | Per-subprocess in `SelectKeyAsync()` |
| S5 | `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` | 92 | `startInfo.Environment["SOFTHSM2_CONF"] = session.ConfigurationPath` | Per-subprocess in `CreateAsync()` |
| S6 | `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs` | 109 | `env["SOFTHSM2_CONF"] = _hsm.Softhsm2Conf` | Per-subprocess in `CanSignWithJsign_IfAvailable()` |
| S7 | `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs` | 137 | `env["SOFTHSM2_CONF"] = _hsm.Softhsm2Conf` | Per-subprocess in `RunPkcs11Tool()` |

### 2.3 Shell Script ENV EXPORT (SCRIPT-SCOPED, SAFE)

| # | File | Line | Code |
|---|------|------|------|
| SH1 | `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | 48 | `export SOFTHSM2_CONF="$CONF_FILE"` |
| SH2 | `tests/ci/smoke-test-softhsm.sh` | 54 | `export SOFTHSM2_CONF="$CONF_FILE"` |

Both export only within their own shell process (invoked via `Process.Start`), never affecting the parent .NET test process. **SAFE.**

### 2.4 CI Workflow (JOB-SCOPED)

| # | File | Line | Code |
|---|------|------|------|
| CI1 | `.github/workflows/test.yml` | 74 | `eval "$(bash setup.sh)"` — sets SOFTHSM2_CONF in CI job env |

CI runs serially at the job level — no parallel test concern. The env remains set for subsequent steps (`dotnet test`). This means in CI, `SoftHsmSigningTool.IsAvailable()` WOULD return `true` — masking the fact that individual test runs without this env variable would see `false`.

### 2.5 Documentation / Config References (NO CODE IMPACT)

| # | File | Lines |
|---|------|-------|
| D1 | `docs/development.md` | 177, 219, 238, 296, 371, 691, 796, 874, 966, 997 |
| D2 | `.env.example` | 18 |
| D3 | `tests/SealForge.Tests/Infrastructure/SoftHsm/README.md` | 13 |

These are examples, comments, and documentation — no runtime mutation.

---

## 3. Fixture Inventory — Lifetimes, Collections, Parallelization

### 3.1 Fixture A: `SealForge.Tests.SoftHsmTokenFixture`

```
File:      tests/SealForge.Tests/SoftHsmTokenFixture.cs
Interface: IAsyncDisposable
Lifetime:  Per-instance (constructor → InitializeAsync → DisposeAsync)
Collection: NONE (default collection, runs in parallel with other non-collection tests)
Token dir: /tmp/softhsm-fixture-{Guid.NewGuid()}
CONF path: {TokenDir}/softhsm2.conf
Mutation:  NONE (per-subprocess only, line 85)
Race safe: YES — unique temp dir per instance, no process-wide mutation
```

### 3.2 Fixture B: `SealForge.Tests.Infrastructure.SoftHsm.SoftHsmTokenFixture`

```
File:      tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenFixture.cs
Interface: IAsyncDisposable
Lifetime:  Per-instance (constructor → InitializeAsync → DisposeAsync)
Collection: Used INSIDE SoftHsmColl via SoftHsmTokenSigningTests
Token dir: /tmp/sealforge-softhsm-{Guid.NewGuid()}
CONF path: Parsed from setup.sh stdout (line 103), never set process-wide
Mutation:  NONE — explicit comments at lines 105-107 and 130
Race safe: YES — unique temp dir, per-subprocess env
```

### 3.3 Test Class: `SoftHsmSigningE2ETests`

```
File:      tests/SealForge.Tests/SoftHsmSigningE2ETests.cs
Collection: SoftHsmColl [CollectionDefinition(nameof(SoftHsmColl), DisableParallelization = true)]
Lifetime:  IAsyncLifetime (InitializeAsync → tests → DisposeAsync)
Token dir: /tmp/softhsm-e2e-{Guid.NewGuid()}
CONF path: {_tokenDir}/softhsm2.conf (line 54)
Mutation:  NONE — explicit comments at lines 94-96
Race safe: YES — serialized collection, per-subprocess env
```

### 3.4 Test Class: `SoftHsmTokenSigningTests`

```
File:      tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs
Collection: SoftHsmColl [Collection("SoftHsmColl")]
Lifetime:  IAsyncLifetime (uses SoftHsmTokenFixture internally)
CONF path: Via SoftHsmTokenFixture
Mutation:  NONE — per-subprocess env dict
Race safe: YES — serialized collection (same SoftHsmColl)
```

### 3.5 Test Class: `Pkcs11KeyAccessProviderSessionTests`

```
File:      tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs
Collection: NONE (default collection — RUNS IN PARALLEL with other default tests)
Lifetime:  Per-test (no IAsyncLifetime, creates/disposes SoftHsmSession per test)
Token dir: /tmp/sealforge-pkcs11-session-{Guid.NewGuid()}
Mutation:  NONE — per-subprocess env on ProcessStartInfo
Race safe: YES — unique temp dir, per-subprocess env
```

NOTE: This class does NOT belong to `SoftHsmColl`. It runs in the default parallel collection alongside other tests. Since it creates isolated tokens with unique dirs, this is safe — but it means `softhsm2-util` could be invoked concurrently from this class AND from `SoftHsmColl`. Since both pass explicit `SOFTHSM2_CONF` to subprocesses, this is safe.

### 3.6 Test Class: `SoftHsmSigningToolTests`

```
File:      tests/SealForge.Tests/SoftHsmSigningToolTests.cs
Collection: NONE (default collection — RUNS IN PARALLEL)
Lifetime:  Per-test (no fixture, pure unit tests)
Mutation:  Calls IsAvailable() at line 87 which reads process-wide SOFTHSM2_CONF (R1)
Race safe: CONDITIONAL — the IsAvailable() call reads global state. In current paradigm (no process-wide set) it returns false — benign. But if CI sets it, IsAvailable() returns true and the test verifies the return is non-throwing — still benign.
```

---

## 4. Collection Map

```
Assembly: SealForge.Tests.dll
├── SoftHsmColl [DisableParallelization=true]
│   ├── SoftHsmSigningE2ETests          (IAsyncLifetime)
│   └── SoftHsmTokenSigningTests        (IAsyncLifetime, uses SoftHsmTokenFixture)
│
├── Default Collection [PARALLEL]
│   ├── Pkcs11KeyAccessProviderSessionTests   (creates isolated SoftHSM tokens)
│   ├── SoftHsmSigningToolTests               (unit tests, no real SoftHSM)
│   ├── SoftHsmTokenFixture                   (fixture, not a test class)
│   └── ... 47+ other test classes
```

**Inter-collection parallelism:** `SoftHsmColl` runs serially within itself BUT in parallel with the default collection. This is intentional and safe because:
- `SoftHsmColl` creates its own token dir (`/tmp/softhsm-e2e-*`)
- `Pkcs11KeyAccessProviderSessionTests` creates its own token dir (`/tmp/sealforge-pkcs11-session-*`)
- Both pass explicit `SOFTHSM2_CONF` to every subprocess
- No shared disk state, no shared env state

---

## 5. Race Window Analysis

### 5.1 CRITICAL: `SoftHsmSigningTool.IsAvailable()` (R1)

**Location:** `tests/SealForge.Tests/SoftHsmSigningTool.cs:98`

```csharp
public static bool IsAvailable()
{
    // ...
    var conf = Environment.GetEnvironmentVariable("SOFTHSM2_CONF");
    if (string.IsNullOrEmpty(conf) || !File.Exists(conf))
        return false;
    return true;
}
```

**Problem:** This reads the *process-wide* environment variable. In the new paradigm (where tests never set it), it always returns `false` — making the method effectively dead. However:

- In **CI** (`test.yml` line 74), `eval "$(bash setup.sh)"` sets SOFTHSM2_CONF in the CI step's shell. The subsequent `dotnet test` step inherits this env, so `IsAvailable()` returns `true` in CI — but individual test classes that do NOT use this method are unaffected since they pass config per-subprocess.
- In **local dev without manual `export`**, `IsAvailable()` returns `false` — tests that gate on it won't run.
- No test currently gates on `SoftHsmSigningTool.IsAvailable()` as a prerequisite. Only `SoftHsmSigningToolTests` calls it to check it doesn't throw (line 87).

**Severity:** LOW. The method is misleading and its behavior is environment-dependent, but it doesn't cause test failures or incorrect results. It's a design smell.

**Recommendation:** Either:
1. Remove `IsAvailable()` entirely (if unused by real test gating), OR
2. Change it to accept an explicit config path parameter: `IsAvailable(string softhsmConfPath)`

### 5.2 BENIGN: Two Parallel `softhsm2-util` Invocations

When `Pkcs11KeyAccessProviderSessionTests` (default collection, parallel) and `SoftHsmColl` tests run at the same time, `softhsm2-util --init-token` is called in parallel. Since both pass explicit `SOFTHSM2_CONF` in their subprocess environments, they target different token directories. **No race.**

### 5.3 BENIGN: Default `~/.config/softhsm2/softhsm2.conf`

If a default SoftHSM config exists at the standard location AND `SOFTHSM2_CONF` is unset, `softhsm2-util` would use it. Two parallel invocations could clash on the default token store. **Not applicable here** — all our invocations pass explicit `SOFTHSM2_CONF`.

### 5.4 NOT A RACE: `setup.sh` exports

`export SOFTHSM2_CONF=...` inside `setup.sh` and `smoke-test-softhsm.sh` are shell-local. When called via C# `Process.Start`, the export dies with the subprocess. **Safe.**

---

## 6. Recommended Isolation Points

### Fix 1: Remove or Parameterize `IsAvailable()` (LOW EFFORT)

**File:** `tests/SealForge.Tests/SoftHsmSigningTool.cs`

Option A — Remove entirely:
- Delete the static `IsAvailable()` method (lines 84-103)
- Delete the test `IsAvailable_ReturnsBoolean` in `SoftHsmSigningToolTests.cs` (lines 83-88)
- Rationale: no production code gates on this method

Option B — Parameterize:
```csharp
public static bool IsAvailable(string? softhsmConfPath = null)
{
    // ... module check ...
    var conf = softhsmConfPath
        ?? Environment.GetEnvironmentVariable("SOFTHSM2_CONF");
    if (string.IsNullOrEmpty(conf) || !File.Exists(conf))
        return false;
    return true;
}
```

### Fix 2: Reconsider `Pkcs11KeyAccessProviderSessionTests` Collection (LOW PRIORITY)

**File:** `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs`

This test class creates real SoftHSM tokens (calls `softhsm2-util --init-token`) in the default (parallel) collection. While currently safe (unique dirs, per-subprocess env), it's conceptually fragile — if a future developer clones the SoftHSM initialization logic without preserving the isolation pattern, they could introduce a race.

**Option:** Add `[Collection("SoftHsmColl")]` to this class. Cost: these tests become serialized with other SoftHSM tests, but given they run in < 1 second each, this is negligible. Benefit: clear semantic grouping — "everything that touches SoftHSM is in one serialized collection."

### Fix 3: Document the Pattern (DOCS)

File: `tests/SealForge.Tests/Infrastructure/SoftHsm/README.md`

Add a "Pattern" section explaining the isolation contract:
```markdown
## Isolation Contract

- NEVER set SOFTHSM2_CONF process-wide (no `Environment.SetEnvironmentVariable`)
- ALWAYS pass SOFTHSM2_CONF per-subprocess via `ProcessStartInfo.Environment`
- ALWAYS use unique token directories (`Path.GetTempPath() + Guid`)
- ALWAYS call `process.Dispose()` or use `using` to clean up subprocesses
```

---

## 7. Verification Checklist

For another engineer implementing fixes based on this report:

- [ ] `SoftHsmSigningTool.IsAvailable()` no longer reads process-wide env (or removed)
- [ ] All SOFTHSM2_CONF mutations are exclusively per-subprocess (verified)
- [ ] No `Environment.SetEnvironmentVariable("SOFTHSM2_CONF", ...)` exists in the codebase
- [ ] All SoftHSM tests can run in parallel with other test collections (verified)
- [ ] CI `test.yml`: the `eval "$(bash setup.sh)"` step doesn't interfere with parallel test execution (verified — CI runs single-threaded at job level)
- [ ] `dotnet test` passes with parallelization enabled (default xUnit behavior)

---

## 8. Files Touched During Audit

| File | Role |
|------|------|
| `tests/SealForge.Tests/SoftHsmTokenFixture.cs` | Fixture (root) — per-subprocess env |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenFixture.cs` | Fixture (infra) — per-subprocess env |
| `tests/SealForge.Tests/SoftHsmSigningTool.cs` | CONTAINS ISSUE: IsAvailable() reads process-wide env |
| `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs` | SoftHsmColl member — per-subprocess env |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs` | SoftHsmColl member — per-subprocess env |
| `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` | Default collection — per-subprocess env |
| `tests/SealForge.Tests/SoftHsmSigningToolTests.cs` | Default collection — calls IsAvailable() |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | Shell script — process-scoped export |
| `tests/ci/smoke-test-softhsm.sh` | Shell script — process-scoped export |
| `.github/workflows/test.yml` | CI — sets SOFTHSM2_CONF in job env |
| `docs/development.md` | Documentation references |
| `.env.example` | Documentation reference |

---

## 9. Conclusion

The SoftHSM test infrastructure is **well-isolated.** The prior fix (commit a0d7cdf) successfully eliminated process-wide mutations. All subprocess invocations use explicit `SOFTHSM2_CONF` via `ProcessStartInfo.Environment`, and all token directories are unique per instance.

**One item needs attention:** `SoftHsmSigningTool.IsAvailable()` still reads the process-wide environment variable (Section 5.1, Fix 1). This is the only remaining coupling to global SOFTHSM2_CONF state. The fix is straightforward — either remove the method or parameterize it.

Test totals and skip status are not fixed in this report. Use [testing.md](testing.md) and actual run output for current verification and coverage. The reconciliation snapshot above records that R1 was closed by removal of the targeted files.
