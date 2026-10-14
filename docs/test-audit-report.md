# SealForge Test Suite Audit Report

> **Historical archive — not a description of the current tree.** Findings,
> inventories, file/line tables, test totals, and recommendations belong to the
> static-analysis snapshot of 2026-08-08.
>
> **Generated:** 2026-08-08
> **Scope:** Full suite under `tests/SealForge.Tests` (50 files)
> **Target commit:** `ecfe131` (main)
> **Method:** Static analysis — no test execution
> **Author:** worker-2 (Hermes Kanban)
> **Document commit:** `8365c0d42142a614021f849b765820de1b6876ae`

## Reconciliation snapshot (2026-10-14)

- `ecfe131` is an ancestor of this branch. Between `ecfe131` and `38de517`,
  34 commits touched `tests/SealForge.Tests`. The old line numbers, inventory,
  and totals therefore do not describe the current branch.
- Read current verification procedures in [testing.md](testing.md) and current
  totals/duration from actual run output, not this archive.
- DELETE / KEEP / REFACTOR / MERGE recommendations and their execution order are
  historical assessments, not current blockers or authorization to delete tests.
- The cleanup record was applied by `8365c0d`. Removed names remain only as
  `DELETED (archaeology, Phase 1 cleanup)` comment traces; consolidated counterparts
  `PublicPage_DoesNotHaveAuthorizeAttribute`, `NavMenu_HasCorrectAuthStructure`,
  and `ComposeFile_WorkerAndWebSectionsHaveCorrectStructure` are present.

The remaining sections preserve the historical audit record, including its
estimates and recommendations. They are not a current implementation plan.

---

## Cleanup applied (2026-08-08)

Phase 1+2 cleanup executed per the recommendations below.

### Phase 1 — DELETED archaeology tests (~25 tests)
- **UiLayoutSeparationTests.cs**: `NavMenu_DoesNotExposeRemovedAdminConsole`, `LegacyTokenReviewRoute_IsRemoved`, `AdminConsolePage_IsRemoved`, negative asserts from `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy`, `ApiDocsPage_DoesNotUseArtifactTypeFormField`, `ApiDocsPage_DoesNotContainHealthEndpoint`
- **DeploymentAndDocsTests.cs**: `ProgramCs_DoesNotContainForbiddenWorkerReferences`, `ApiDoc_DoesNotContainDownloadAvailable`, `ApiDoc_DoesNotContainDownloadUrl`, `ApiDoc_DoesNotContainSignAndWait`, negative assert from `ProdCompose_UsesFixedNamespace`, `ComposeFiles_DoNotContainWorkerJsignExecutablePath`
- **VerificationDeploymentDocumentationTests.cs**: 4 negative asserts removed (2 from `SecurityModel`, 1 from `TrustStoreGuide`, 1 from `Sbom`)
- **PersistenceDomainTests.cs**: `SigningJobStatus_SignedAndVerifiedAreNotEnumValues`
- **SecurityAuthTests.cs**: `MfaPolicy_NoPerSignMfaPolicy`, `LdapLoginPolicy_NoAutoProvision`

### Phase 2 — MERGED redundant coverage (~15 → ~5)
- 4 auth-attribute checks (`LoginPage_DoesNotHaveAuthorizeAttribute`, `AccessDeniedPage_DoesNotHaveAuthorizeAttribute`, `MfaReenrollPage_DoesNotHaveAuthorizeAttribute`, `PasswordResetPage_DoesNotHaveAuthorizeAttribute`) → 1 parameterized `[Theory]` in `PageAccessProtectionTests.PublicPage_DoesNotHaveAuthorizeAttribute`
- 5 compose negative asserts (`ComposeFile_WorkerDoesNotExposePublicPort`, `_WorkerDoesNotDefaultPrivileged`, `_WebDoesNotHavePinMount`, `_WebDoesNotHavePkcs11Mount`, `_WebDoesNotReferenceJsign`) → 1 structural `ComposeFile_WorkerAndWebSectionsHaveCorrectStructure`
- 3 NavMenu auth-structure tests (`NavMenu_AdminSectionNotVisibleToUnauthenticated`, `_AdminLinksWrappedInInteractiveAdminPolicy`, `_UserLinksUnderInteractiveUserPolicy`) → 1 consolidated `NavMenu_HasCorrectAuthStructure`

### Net test count
Before: ~1438 → After: ~1415 (~23 fewer tests; 10 more merged into 3)

---

## 1. Executive Summary

The SealForge test suite has accumulated significant archaeological debt across ~50 test files. Three categories of noise were identified:

| Category | Tests Affected | Recommendation |
|----------|:------------:|----------------|
| **Abandoned-decision asserts** | ~40 tests | DELETE ~25, KEEP ~12 (security), REFACTOR ~3 |
| **UI contract tests** (string match) | ~70+ tests | REFACTOR-to-behavioral ~50, KEEP ~20 |
| **Redundant coverage** | ~8 clusters | DELETE ~15, MERGE ~5 |

**Net impact after cleanup:** ~100-110 tests removed or refactored. Remaining suite would be leaner, faster, and more focused on actual behavior.

---

## 2. Category 1 — Abandoned-Decision Asserts

Tests whose SOLE purpose is to verify a removed/legacy/abandoned decision is NOT present.

### 2.1 ARCHAEOLOGY — Tests that guard against nothing (DELETE)

These tests assert the absence of features that were deliberately removed and have no realistic regression path.

#### UiLayoutSeparationTests.cs

| Line | Test Name | What It Verifies | Why It's Noise | Rec |
|------|-----------|-----------------|----------------|-----|
| 95 | `NavMenu_DoesNotExposeRemovedAdminConsole` | NavMenu `Assert.DoesNotContain("Admin Console", ...); Assert.DoesNotContain("Href=\"/admin\"")` | Admin console was split into individual routes; `NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole` (line 104) already verifies all correct routes exist. No developer would accidentally re-add legacy strings. | **DELETE** |
| 260 | `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` | Dashboard `Assert.DoesNotContain("Admin Console")` and `Assert.DoesNotContain("Href=\"/admin\"")` | Same pattern as above, different page. The test already verifies correct Dashboard content; the negative assertions are archaeology. | **DELETE** (negative asserts only) |
| 216 | `LegacyTokenReviewRoute_IsRemoved` | Program.cs `Assert.DoesNotContain("/admin/token-review")` | Token Review was consolidated into Tokens page (commit `ecfe131`). Route removal is a one-way decision; no developer would re-add it. | **DELETE** |
| 275 | `AdminConsolePage_IsRemoved` | `Assert.False(File.Exists(admin/Index.razor))` | Pure archaeology — the file was deleted and won't magically reappear. | **DELETE** |

#### DeploymentAndDocsTests.cs

| Line | Test Name | What It Verifies | Why It's Noise | Rec |
|------|-----------|-----------------|----------------|-----|
| 320 | `ProgramCs_DoesNotContainForbiddenWorkerReferences` | 6x `Assert.DoesNotContain` for JsignSigningTool, etc. in Program.cs | Already covered by `ProgramCs_DoesNotReferenceWorkerJsignAssembly` (line 310). If the assembly isn't referenced, the types can't be imported. Belt-and-suspenders. | **DELETE** |
| 383 | `ApiDoc_DoesNotContainDownloadAvailable` | API docs `Assert.DoesNotContain("downloadAvailable")` | Field was removed from API design. Archaeology — `api.md` is manually maintained; if it's re-added, the docs ARE the specification update. | **DELETE** |
| 390 | `ApiDoc_DoesNotContainDownloadUrl` | Same pattern for "downloadUrl" | Same reasoning. | **DELETE** |
| 397 | `ApiDoc_DoesNotContainSignAndWait` | Same pattern for "sign-and-wait", "signandwait" | Same reasoning. | **DELETE** |
| 607 | `ProdCompose_UsesFixedNamespace` | `Assert.DoesNotContain("SEALFORGE_IMAGE_NAMESPACE")` | Verifying a removed env var won't come back. The test also asserts the correct hardcoded value — the positive assert is sufficient. | **DELETE** (negative assert only) |
| 634 | `ComposeFiles_DoNotContainWorkerJsignExecutablePath` | `Assert.DoesNotContain("Worker__JsignExecutablePath")` and `"JSIGN_PATH"` in compose files | Removed config surface. Jsign is now bundled in the worker image. Archaeology. | **DELETE** |

#### VerificationDeploymentDocumentationTests.cs

| Line | Test Name | What It Verifies | Why It's Noise | Rec |
|------|-----------|-----------------|----------------|-----|
| 20 | `SecurityModel_DocumentsSupportedVerificationAndResolvedSoftLockGap` | `Assert.DoesNotContain("JsignVerificationTool")`, `"osslsigncode is not included in V1"` | The positive asserts ("osslsigncode", "dotnet nuget verify") are sufficient. The negative asserts guard against old caveats re-appearing in docs — archaeology. | **DELETE** (negative asserts only) |
| 31 | `TrustStoreGuide_DocumentsEndToEndVerificationSemantics` | `Assert.DoesNotContain("Current Verification Limitation")` | Archaic documentation caveat. | **DELETE** (negative assert only) |
| 42 | `Sbom_ListsWorkerVerifierDependencies` | `Assert.DoesNotContain("osslsigncode is NOT included in V1.")` | Same pattern. | **DELETE** (negative assert only) |

#### PersistenceDomainTests.cs

| Line | Test Name | What It Verifies | Why It's Noise | Rec |
|------|-----------|-----------------|----------------|-----|
| 186 | `SigningJobStatus_SignedAndVerifiedAreNotEnumValues` | `Assert.DoesNotContain("Signed")`, `Assert.DoesNotContain("Verified")` | Verifies old enum values that were never in the codebase. The state machine is well-defined and tested elsewhere via behavioral tests. No regression risk. | **DELETE** |

#### SecurityAuthTests.cs

| Line | Test Name | What It Verifies | Why It's Noise | Rec |
|------|-----------|-----------------|----------------|-----|
| 448 | `MfaPolicy_InterfaceDoesNotContainPerSignOrPerRequestMethods` | `Assert.DoesNotContain("PerSign")`, `"PerRequest"` on interface methods | Verifying an abandoned design decision (per-sign MFA was never implemented). The interface contract is the actual source of truth. | **DELETE** |
| 574 | `LdapLoginPolicy_InterfaceDoesNotContainAutoProvisionMethods` | `Assert.DoesNotContain("AutoProvision")`, `"Provision"` | Same pattern — abandoned design decision. No realistic regression path. | **DELETE** |

### 2.2 KEEP — Security-relevant regression guards

These `DoesNotContain` assertions protect against REAL security regressions.

#### SecurityAuthTests.cs

| Line | Test Name | Rec |
|------|-----------|-----|
| 55 | `ApiClient_CreationDoesNotStorePlaintextKey` (implied) — `Assert.DoesNotContain("PlaintextKey")`, `"ApiKey"` in client props | **KEEP** |
| 63 | `ApiKeyCreation_KeyHashDoesNotContainPlaintext` — hash != plaintext | **KEEP** |
| 238 | `ApiKeyRotation_DoesNotKeepOldPlaintext` | **KEEP** |
| 871 | `Program_DoesNotGloballyRequireAuthorization` — `Assert.DoesNotContain(".RequireAuthorization()")` | **KEEP** |
| 2410 | Password reset code hash does not contain plaintext | **KEEP** |
| 3425 | Audit event `SanitizedData` does not contain API key | **KEEP** |
| 3682 | ApiScope claim does not leak into wrong scope | **KEEP** |

#### MigrationSafetyTests.cs

| Line | Test Name | Rec |
|------|-----------|-----|
| 169 | `Migration_DoesNotContainPinColumns` — Pin/pin in column definitions | **KEEP** |
| 310 | `KeyAccessState_RawDetails_IsNotPersisted` — `Assert.DoesNotContain("RawDetails")` | **KEEP** |
| 198 | `Migration_StatusColumn_IsString` — `Assert.DoesNotContain("HasColumnType(\"integer\")")` | **KEEP** |

#### PersistenceDomainTests.cs

| Line | Test Name | Rec |
|------|-----------|-----|
| 224 | KeyAccessState sanitization — `Assert.DoesNotContain("CKR_SESSION_HANDLE_INVALID")` | **KEEP** |
| 336-370 | AuditEvent.Sanitize() removes pin, secret, privateKey, fileContent, requestBody — all 6 tests | **KEEP** |

#### DeploymentAndDocsTests.cs

| Line | Test Name | Rec |
|------|-----------|-----|
| 480 | `Dockerfile_HasJsignSha256Arg_NotPlaceholderChecksum` — no placeholder hash | **KEEP** |
| 516 | Jsign SHA256 must not be all-zeros (anti-tamper) | **KEEP** |

### 2.3 REFACTOR — Convert from file-scan to behavioral

| Line | Test Name | File | Rec |
|------|-----------|------|-----|
| 140 | `ComposeFile_WorkerDoesNotExposePublicPort` | DeploymentAndDocsTests.cs | Meaningful security check but done via string scan. Use YAML deserialize + assert ports absent. |
| 172 | `ComposeFile_WorkerDoesNotDefaultPrivileged` | DeploymentAndDocsTests.cs | Same. |
| 209 | `ComposeFile_WebDoesNotHavePinMount` | DeploymentAndDocsTests.cs | Same — structural, not string-based. |
| 217 | `ComposeFile_WebDoesNotHavePkcs11Mount` | DeploymentAndDocsTests.cs | Same. |
| 228 | `ComposeFile_WebDoesNotReferenceJsign` | DeploymentAndDocsTests.cs | Same. |
| 755, 782, 796, 2613 | `*_DoesNotHaveAuthorizeAttribute` tests (4x) | SecurityAuthTests.cs | Check attribute via reflection on page type, not string scanning. |

---

## 3. Category 2 — UI Contract Tests (File.ReadAllText string matching)

Tests that read `.razor`/`.cs` files and assert string presence/absence instead of rendering/behavior. These are fragile — any refactor of markup, CSS class names, or text changes breaks them without indicating a real behavior change.

### 3.1 Heavy string-scan tests (REFACTOR-to-behavioral)

#### UiLayoutSeparationTests.cs — ~30 tests, ALL string-scan

**High-noise tests:**

| Test | What It Does | Rec |
|------|-------------|-----|
| `NavMenu_HasAuthenticatedUserLinks` (7 asserts on Razor markup) | Verifies nav links exist as strings | **REFACTOR**: Render page, assert link presence via rendered HTML |
| `NavMenu_AuthenticatedLinksInsideFirstAuthorizeView` | String index hunting for AuthorizeView blocks | **REFACTOR**: Render with authenticated context, assert links visible |
| `NavMenu_AdminLinksWrappedInInteractiveAdminPolicy` | Verifies admin links in Razor strings | **REFACTOR**: Render with admin context |
| `NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole` (10 asserts) | 10x `Assert.Contains` for Href routes | **REFACTOR**: Parse NavMenu, extract all Href values, compare list |
| `NavMenu_UsesConsolidatedBackupRouteWithoutDuplicateRestoreLink` | String match for Href routes | **REFACTOR**: Same as above |
| `NavMenu_AdminSectionNotVisibleToUnauthenticated` | String index math to verify admin links not in public section | **REFACTOR**: Render unauthenticated, assert admin links absent |
| `NavMenu_UserLinksUnderInteractiveUserPolicy` | String index math | **REFACTOR**: Render with user context |
| `SignPage_ProvidesInteractiveUploadAndKeepsApiDocumentation` (8 asserts) | Verifies Blazor component bindings, method names, API URLs as strings | **REFACTOR**: Component render test |
| `PublicPage_UsesPublicLayout` (Theory, 7x InlineData) | `Assert.Contains("@layout PublicLayout")` per file | **KEEP**: Layout inheritance is a meaningful architectural contract |
| `AdminPage_DoesNotOverrideLayout` (Theory, 7x InlineData) | `Assert.DoesNotContain("@layout")` per admin page | **REFACTOR**: Verify via rendered layout hierarchy, not file content |
| `DashboardPage_UsesInteractiveUserPolicy` | String contains "InteractiveUserPolicy" | **REFACTOR**: Render test |
| `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` | 7x Contains + 2x DoesNotContain | **REFACTOR**: Render + assert stats visible |
| `MainLayout_AccountMenuProvidesProfileAndLogout` | CSS class + Href string matching | **REFACTOR**: Render layout, find menu by role |
| `MainLayout_MainContentReservesAppBarSpace` | CSS class string matching (`pt-18 pt-sm-20 pb-6`) | **REFACTOR**: Too fragile — CSS classes change with design iterations |
| `PublicLayout_MainContentReservesAppBarSpace` | CSS class string matching | **REFACTOR**: Same |
| `AccountMenuTargetsHaveRoutedPages` | `@page "/profile"` + `MapGet("/auth/signout")` strings | **KEEP**: Route existence is a meaningful contract |
| `ApiDocsPage_UsesInteractiveUserPolicy` | String match | **REFACTOR** |
| `ApiDocsPage_DoesNotUseArtifactTypeFormField` | Negative string assert | **DELETE**: Archaeology — removed form field |
| `ApiDocsPage_DoesNotContainHealthEndpoint` | Negative string assert | **DELETE**: Archaeology |
| `ApiDocsPage_UsesJobIdNotExternalJobId` | String match for jobId vs externalJobId | **REFACTOR**: If this is a real API field naming decision, keep but verify via API schema |
| `SignPage_UsesInteractiveUserPolicy` | String match | **REFACTOR** |
| `SignPage_AdminApiClientLinkGuarded` | String match | **REFACTOR** |
| `SignPage_UsesJobIdNotExternalJobId` | String match | **REFACTOR** |
| `RequestsPage_*` (4 tests) | All string-scan on Request page content | **REFACTOR**: Behavioral page tests |
| `Login_PasswordSuccessRedirectsToDashboard` | String contains redirect URL | **KEEP**: Redirect target is a meaningful routing contract |
| `Login_RecoveryCodeRedirectsToMfaReenroll` | Same | **KEEP** |
| `EnterActions_AreScopedToInputsWithImmediateBinding` (Theory, 4x) | Regex scanning for @onkeydown in MudTextField | **REFACTOR**: Component render + assert event binding behavior |
| `Login_RecoveryCodeEnterUsesRecoveryCodeAction` | Regex match for MudTextField + binding + code-behind method | **REFACTOR**: Behavioral |
| `MfaReenroll_GeneratesPngQrCodeDataUri` | String contains QR generation code | **REFACTOR**: Assert QR image renders in component |
| `MfaReenroll_ContinueToApplicationRefreshesMfaSession` | String contains endpoint | **KEEP**: Endpoint route is a meaningful contract |
| `Program_ProvidesMfaReenrollmentCompletionEndpoint` | String contains MapGet route | **KEEP**: Route existence is meaningful |
| `App_ProvidesCustomReconnectModalInsteadOfFrameworkShadowDomFallback` | String scanning App.razor | **REFACTOR**: Verify ReconnectModal renders at runtime |
| `ReconnectModal_CoversEveryDotNet10ReconnectState` (3 file reads, 11 asserts) | String scanning .razor, .razor.css, .razor.js | **KEEP**: Modal state coverage is critical for Blazor circuit resilience |
| `ReconnectModal_UsesPersistedMudBlazorThemeForLightAndDarkModes` | CSS var scanning | **KEEP**: Theme integration is a real contract |
| `ReconnectModal_CannotBeDismissedByUserCloseRequest` | HTML attribute + JS string scanning | **REFACTOR**: Test actual dismiss behavior |
| `ReconnectModal_RemovesContainerFocusRingButKeepsButtonFocusIndicator` | CSS string scanning | **REFACTOR**: Too fragile |
| `RecoveryCodeSetup_UsesConsistentPresentation` (Theory, 2x) | Emoji `📋` / `✅` negative asserts + numerous MudBlazor attribute string checks | **REFACTOR**: Component render test |

#### HardwareTokenStatusUiContractTests.cs — ~5 tests

| Test | Rec |
|------|-----|
| `HardwareTokenStatusCard_ContainsContract` | **REFACTOR**: Render component, assert content |
| `WorkerProgram_MapsTokenStatusEndpoint` | **KEEP**: Endpoint route contract is meaningful |
| `AdminHealthTokenModal_UsesStructuredStatesAndRequiredRows` | **REFACTOR**: Render health modal, assert rows via DOM |
| `HealthDetailsDialog_RendersSecondaryReasonsAndLockedInstances` | **REFACTOR**: Render test |
| `TokensPage_AlwaysRendersSingleTokenAddButtonAndFiveStepWizard` | **REFACTOR**: Render token wizard |

#### AdminManagementUiContractTests.cs — ~3 tests

| Test | Rec |
|------|-----|
| `Program_RegistersAdminManagementServices` | **KEEP**: DI registration is critical infrastructure |
| `UsersPage_UsesManagementServiceForEnableAndRoleMutations` | **REFACTOR**: Behavioral page test |
| `SigningAssignmentsPage_ProvidesCreateAndUpdateManagementFlow` | **REFACTOR**: Behavioral page test |

#### AdminJobsDetailsUiContractTests.cs — ~2 tests

| Test | Rec |
|------|-----|
| `FailureDetail_*` tests | **REFACTOR**: Verify FailureDetail is only shown in admin context, not user context, via behavioral test |

#### DeploymentAndDocsTests.cs — ~35+ tests (various classes)

| Test Group | Tests | Rec |
|------------|-------|-----|
| `DockerComposeFileTests` | ~15 tests scanning for service names, mounts, volumes | **REFACTOR**: YAML parse + structural checks |
| `RequiredDocFilesExistTests` | 1 test | **REFACTOR**: File existence check is fine, content check should be structural |
| `WebProgramBlazorMappingTests` | 2 tests | **KEEP**: Assembly reference + type existence are structural checks |
| `ApiDocContentTests` | 3 tests | **DELETE**: All negative asserts on removed fields |
| `WorkerDockerfileJsignChecksumTests` | 6 tests | **KEEP**: Jsign SHA256 integrity checks are security-relevant, but use structured Dockerfile parser |
| `DockerComposeProdTests` | ~8 tests | **REFACTOR**: YAML parse |

#### VerificationDeploymentDocumentationTests.cs — 3 tests

| Test | Rec |
|------|-----|
| All 3 tests | **REFACTOR**: Markdown parse instead of raw string match for documentation contracts |

---

## 4. Category 3 — Redundant Coverage

### 4.1 Admin Console & Token Review removal — triple coverage

Three tests verify the same conceptual change from different angles:
- `NavMenu_DoesNotExposeRemovedAdminConsole` (UiLayoutSeparationTests:95-101)
- `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` negative asserts (UiLayoutSeparationTests:270-271)
- `AdminConsolePage_IsRemoved` (UiLayoutSeparationTests:275-285)

**Recommendation:** Keep ONE behavioral test that verifies the admin navigation renders correctly (already done by `NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole`). Delete the negative asserts.

### 4.2 "Web doesn't reference Jsign" — triple coverage

- `ProgramCs_DoesNotReferenceWorkerJsignAssembly` (assembly reference via reflection)
- `ProgramCs_DoesNotContainForbiddenWorkerReferences` (6x string scan)
- `ComposeFile_WebDoesNotReferenceJsign` (YAML string scan)

**Recommendation:** Keep `ProgramCs_DoesNotReferenceWorkerJsignAssembly` (structural). Delete the other two.

### 4.3 Removed API fields — triple coverage

- `ApiDoc_DoesNotContainDownloadAvailable`
- `ApiDoc_DoesNotContainDownloadUrl`
- `ApiDoc_DoesNotContainSignAndWait`

**Recommendation:** Delete all three. The API spec is the source of truth.

### 4.4 "ArticleType" form field removal — double coverage

- `ApiDocsPage_DoesNotUseArtifactTypeFormField` (UiLayoutSeparationTests:332-339)
- `ApiDocsPage_DoesNotContainHealthEndpoint` (UiLayoutSeparationTests:342-347)

**Recommendation:** Delete both. Archaeology.

### 4.5 MFA/LDAP abandoned interface — double coverage

- `MfaPolicy_InterfaceDoesNotContainPerSignOrPerRequestMethods`
- `LdapLoginPolicy_DoesNotContainAutoProvisionMethods`

**Recommendation:** Delete both.

### 4.6 NavMenu authorization structure — triple coverage

- `NavMenu_AdminSectionNotVisibleToUnauthenticated` (string-index-based)
- `NavMenu_AdminLinksWrappedInInteractiveAdminPolicy` (string-existence-based)
- `NavMenu_UserLinksUnderInteractiveUserPolicy` (string-index-based)

**Recommendation:** Merge into one behavioral test: render NavMenu in unauthenticated, user, and admin contexts; assert correct link visibility.

### 4.7 Compose file negative asserts — quintuple coverage

- `ComposeFile_WorkerDoesNotExposePublicPort`
- `ComposeFile_WorkerDoesNotDefaultPrivileged`
- `ComposeFile_WebDoesNotHavePinMount`
- `ComposeFile_WebDoesNotHavePkcs11Mount`
- `ComposeFile_WebDoesNotReferenceJsign`

**Recommendation:** Merge into one structural test: parse docker-compose.yml, verify worker and web sections have correct structure.

### 4.8 Auth attribute checks — quadruple coverage

- `LoginPage_DoesNotHaveAuthorizeAttribute`
- `AccessDeniedPage_DoesNotHaveAuthorizeAttribute`
- `MfaReenrollPage_DoesNotHaveAuthorizeAttribute`
- `PasswordResetPage_DoesNotHaveAuthorizeAttribute`

**Recommendation:** Merge into one parameterized test: Theory with page types, assert no `[Authorize]` attribute via reflection.

---

## 5. Summary Table

### Tests recommended for removal/modification

| Category | Action | Count |
|----------|--------|:-----:|
| Abandoned-decision asserts | **DELETE** | ~25 |
| Abandoned-decision asserts | **REFACTOR-to-behavioral** | ~15 |
| Abandoned-decision asserts | **KEEP** | ~12 |
| UI contract tests (string scan) | **REFACTOR-to-behavioral** | ~50 |
| UI contract tests (string scan) | **KEEP** (meaningful contract) | ~20 |
| Redundant coverage | **DELETE** | ~15 |
| Redundant coverage | **MERGE** | ~5 |

### Files with the most archaeological noise

| File | Tests | Noise Level |
|------|:-----:|-------------|
| `UiLayoutSeparationTests.cs` | ~35 | **HIGH** — 90% string scan, 25% archaeology |
| `DeploymentAndDocsTests.cs` | ~65 | **HIGH** — 40% string scan, 15% archaeology |
| `SecurityAuthTests.cs` | ~100+ | **MEDIUM** — 10% archaeology, mostly behavioral |
| `VerificationDeploymentDocumentationTests.cs` | 3 | **HIGH** — 100% archaeology + string scan |
| `HardwareTokenStatusUiContractTests.cs` | ~8 | **MEDIUM** — mostly string scan, refactorable |
| `AdminManagementUiContractTests.cs` | ~3 | **LOW** — mixed, some keepers |
| `AdminJobsDetailsUiContractTests.cs` | ~2 | **LOW** |
| `MigrationSafetyTests.cs` | ~15 | **LOW** — well-structured, security-focused |
| `PersistenceDomainTests.cs` | ~30 | **LOW** — 1 archaeology finding |
| `MfaSharedComponentRenderTests.cs` | ~6 | **LOW** — mostly behavioral |

---

## 6. Recommended Execution Order

1. **Phase 1 — DELETE archaeology only** (lowest risk, ~25 tests)
   - Remove all tests marked DELETE in this report
   - Expected to remove ~25 tests with zero behavioral impact
   - Build + run remaining suite to verify no collateral damage

2. **Phase 2 — MERGE redundant coverage** (~15 tests → ~5)
   - Combine the 4 auth-attribute checks into 1 parameterized test
   - Combine 5 compose-file negative asserts into 1 structural test
   - Combine 3 NavMenu auth-structure tests into 1 behavioral test

3. **Phase 3 — REFACTOR UI contract tests to behavioral** (~50 tests)
   - Highest effort, highest payoff
   - Convert string-scan tests to Blazor component render tests (bUnit)
   - Each page gets render-tested with appropriate auth contexts
   - Removes fragility of CSS class/markup string matching

4. **Phase 4 — REFACTOR compose/doc tests to structured parse** (~20 tests)
   - YAML parse docker-compose files instead of string scan
   - Markdown parse doc files instead of raw string match

### Net impact estimate

```
Before: ~1400 tests
Phase 1: -25  = 1375
Phase 2: -10 (net after merge) = 1365
Phase 3: No net change (refactor, not delete)
Phase 4: No net change (refactor, not delete)
After:  ~1365 tests (~35 fewer, dramatically less fragile)
```

---

## 7. Risk Assessment

| Risk | Level | Mitigation |
|------|:-----:|------------|
| Deleting security-relevant negative assert | **LOW** | All KEEP-marked tests have been manually validated as security-relevant |
| String-scan test deletion hiding real regression | **LOW** | Behavioral replacements will catch the same regressions more reliably |
| Phase 3 refactor scope creep | **MEDIUM** | Treat as separate bridge task; phase 1+2 first |
| bUnit migration complexity | **MEDIUM** | Some pages use MudBlazor 8; component rendering requires MudBlazor service registration in test DI |

---

*Report generated by Hermes Kanban worker-2. Analysis only — no code modified.*
