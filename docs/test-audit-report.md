# SealForge test paketi denetim raporu

> **Tarihsel arşiv kaydı — güncel durumu anlatmaz.** Bulgular, envanterler, dosya/satır tabloları, test toplamları ve öneriler 2026-08-08 tarihli statik analiz anlık görüntüsüne aittir.
>
> **Oluşturulma:** 2026-08-08
> **Kapsam:** `tests/SealForge.Tests` altındaki paketin tamamı (50 dosya)
> **Hedef commit:** `ecfe131` (main)
> **Yöntem:** Statik analiz — test yürütmesi yok
> **Yazar:** worker-2 (Hermes Kanban)
> **Dosya commit'i:** `8365c0d42142a614021f849b765820de1b6876ae`

---

## Güncel durum (dar kapsamlı uzlaştırma, 2026-10-14)

- Bu rapor `ecfe131` revizyonunu hedefler; o commit bu dalın atasıdır. `ecfe131`..`38de517` arasında `tests/SealForge.Tests` ağacına dokunan 34 commit vardır (uzlaştırma anı: 2026-10-14, HEAD `38de517`). Bu nedenle rapordaki satır numaraları, dosya envanteri ve test toplamları bugünkü branch'i temsil etmez.
- Güncel test doğrulaması ve paket kapsamı için referans [testing.md](testing.md) dosyasıdır. Test sayıları ve toplam süre orada da sabitlenmez; her doğrulama koşumunun kendi çıktısından okunur.
- Bu rapordaki öneriler (DELETE / KEEP / REFACTOR / MERGE ve uygulama sırası) tarihsel değerlendirmedir; güncel eylem listesi ya da blocker değildir. Bu doküman, güncel bir aksiyon olarak test silmeyi önermez.
- "Uygulanan temizlik (2026-08-08)" bölümü, `8365c0d` commit'iyle uygulanan temizliğin tarihsel kaydıdır. Güncel ağaçla tutarlılık: kayıtta silindiği belirtilen adlar artık yalnızca `DELETED (archaeology, Phase 1 cleanup)` yorum izleri olarak durur; birleştirilmiş karşılıklar (`PublicPage_DoesNotHaveAuthorizeAttribute`, `NavMenu_HasCorrectAuthStructure`, `ComposeFile_WorkerAndWebSectionsHaveCorrectStructure`) mevcuttur.

---

## Uygulanan temizlik (2026-08-08)

Phase 1+2 temizliği, aşağıdaki öneriler doğrultusunda yürütüldü.

### Phase 1 — Silinen arkeoloji testleri (~25 test)
- **UiLayoutSeparationTests.cs**: `NavMenu_DoesNotExposeRemovedAdminConsole`, `LegacyTokenReviewRoute_IsRemoved`, `AdminConsolePage_IsRemoved`, `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` içindeki negatif assert'ler, `ApiDocsPage_DoesNotUseArtifactTypeFormField`, `ApiDocsPage_DoesNotContainHealthEndpoint`
- **DeploymentAndDocsTests.cs**: `ProgramCs_DoesNotContainForbiddenWorkerReferences`, `ApiDoc_DoesNotContainDownloadAvailable`, `ApiDoc_DoesNotContainDownloadUrl`, `ApiDoc_DoesNotContainSignAndWait`, `ProdCompose_UsesFixedNamespace` içindeki negatif assert, `ComposeFiles_DoNotContainWorkerJsignExecutablePath`
- **VerificationDeploymentDocumentationTests.cs**: 4 negatif assert kaldırıldı (2 tanesi `SecurityModel`, 1 tanesi `TrustStoreGuide`, 1 tanesi `Sbom`)
- **PersistenceDomainTests.cs**: `SigningJobStatus_SignedAndVerifiedAreNotEnumValues`
- **SecurityAuthTests.cs**: `MfaPolicy_NoPerSignMfaPolicy`, `LdapLoginPolicy_NoAutoProvision`

### Phase 2 — Birleştirilen yinelenen kapsam (~15 → ~5)
- 4 auth-attribute kontrolü (`LoginPage_DoesNotHaveAuthorizeAttribute`, `AccessDeniedPage_DoesNotHaveAuthorizeAttribute`, `MfaReenrollPage_DoesNotHaveAuthorizeAttribute`, `PasswordResetPage_DoesNotHaveAuthorizeAttribute`) → `PageAccessProtectionTests.PublicPage_DoesNotHaveAuthorizeAttribute` içinde 1 parametreli `[Theory]`
- 5 compose negatif assert'i (`ComposeFile_WorkerDoesNotExposePublicPort`, `_WorkerDoesNotDefaultPrivileged`, `_WebDoesNotHavePinMount`, `_WebDoesNotHavePkcs11Mount`, `_WebDoesNotReferenceJsign`) → 1 yapısal `ComposeFile_WorkerAndWebSectionsHaveCorrectStructure`
- 3 NavMenu auth-yapısı testi (`NavMenu_AdminSectionNotVisibleToUnauthenticated`, `_AdminLinksWrappedInInteractiveAdminPolicy`, `_UserLinksUnderInteractiveUserPolicy`) → 1 birleşik `NavMenu_HasCorrectAuthStructure`

### Net test sayısı
Önce: ~1438 → Sonra: ~1415 (~23 test daha az; 10 test daha 3 teste birleştirildi)

---

## 1. Yönetici özeti

SealForge test paketi ~50 test dosyası boyunca belirgin bir arkeolojik borç biriktirmişti. Üç gürültü kategorisi belirlendi:

| Kategori | Etkilenen Test | Öneri |
|----------|:------------:|----------------|
| **Terk edilmiş karar assert'leri** | ~40 test | DELETE ~25, KEEP ~12 (güvenlik), REFACTOR ~3 |
| **UI kontrat testleri** (string eşleştirme) | ~70+ test | REFACTOR-to-behavioral ~50, KEEP ~20 |
| **Yinelenen kapsam** | ~8 küme | DELETE ~15, MERGE ~5 |

**Temizlik sonrası net etki:** ~100-110 test kaldırılacak veya yeniden düzenlenecekti. Kalan paketin daha yalın, daha hızlı ve gerçek davranışa daha odaklı olması bekleniyordu.

---

## 2. Kategori 1 — Terk edilmiş karar assert'leri

Tek amacı kaldırılmış/eski/terk edilmiş bir kararın artık bulunmadığını doğrulamak olan testler.

### 2.1 ARKEOLOJİ — Hiçbir şeyi korumayan testler (DELETE)

Bu testler, bilinçli olarak kaldırılmış ve gerçekçi bir gerileme yolu bulunmayan özelliklerin yokluğunu doğrular.

#### UiLayoutSeparationTests.cs

| Satır | Test Adı | Neyi Doğrular | Neden Gürültü | Öneri |
|------|-----------|-----------------|----------------|-----|
| 95 | `NavMenu_DoesNotExposeRemovedAdminConsole` | NavMenu `Assert.DoesNotContain("Admin Console", ...); Assert.DoesNotContain("Href=\"/admin\"")` | Admin console ayrı rotalara bölünmüştü; `NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole` (satır 104) doğru rotaların var olduğunu zaten doğruluyordu. Hiçbir geliştirici eski string'leri yanlışlıkla geri eklemezdi. | **DELETE** |
| 260 | `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` | Dashboard `Assert.DoesNotContain("Admin Console")` ve `Assert.DoesNotContain("Href=\"/admin\"")` | Yukarıdakiyle aynı desen, farklı sayfa. Test doğru Dashboard içeriğini zaten doğruluyor; negatif assert'ler arkeolojidir. | **DELETE** (yalnız negatif assert'ler) |
| 216 | `LegacyTokenReviewRoute_IsRemoved` | Program.cs `Assert.DoesNotContain("/admin/token-review")` | Token Review, Tokens sayfasında birleştirildi (commit `ecfe131`). Rota kaldırma tek yönlü bir karardır; hiçbir geliştirici geri eklemezdi. | **DELETE** |
| 275 | `AdminConsolePage_IsRemoved` | `Assert.False(File.Exists(admin/Index.razor))` | Saf arkeoloji — dosya silindi ve kendiliğinden geri gelmez. | **DELETE** |

#### DeploymentAndDocsTests.cs

| Satır | Test Adı | Neyi Doğrular | Neden Gürültü | Öneri |
|------|-----------|-----------------|----------------|-----|
| 320 | `ProgramCs_DoesNotContainForbiddenWorkerReferences` | Program.cs içinde JsignSigningTool vb. için 6 kez `Assert.DoesNotContain` | `ProgramCs_DoesNotReferenceWorkerJsignAssembly` (satır 310) bunu zaten kapsıyordu. Assembly referans edilmiyorsa türler import edilemez. Çift emniyet. | **DELETE** |
| 383 | `ApiDoc_DoesNotContainDownloadAvailable` | API dokümanı `Assert.DoesNotContain("downloadAvailable")` | Alan API tasarımından kaldırılmıştı. Arkeoloji — `api.md` elle bakımı yapılan bir dosyadır; yeniden eklenirse spesifikasyon güncellemesi zaten dokümanın kendisidir. | **DELETE** |
| 390 | `ApiDoc_DoesNotContainDownloadUrl` | "downloadUrl" için aynı desen | Aynı gerekçe. | **DELETE** |
| 397 | `ApiDoc_DoesNotContainSignAndWait` | "sign-and-wait", "signandwait" için aynı desen | Aynı gerekçe. | **DELETE** |
| 607 | `ProdCompose_UsesFixedNamespace` | `Assert.DoesNotContain("SEALFORGE_IMAGE_NAMESPACE")` | Kaldırılmış bir ortam değişkeninin geri gelmeyeceğini doğrular. Test ayrıca doğru sabit değeri de doğruluyor — pozitif assert yeterlidir. | **DELETE** (yalnız negatif assert) |
| 634 | `ComposeFiles_DoNotContainWorkerJsignExecutablePath` | Compose dosyalarında `Assert.DoesNotContain("Worker__JsignExecutablePath")` ve `"JSIGN_PATH"` | Kaldırılmış yapılandırma yüzeyi. Jsign artık worker imajına paketlenmiştir. Arkeoloji. | **DELETE** |

#### VerificationDeploymentDocumentationTests.cs

| Satır | Test Adı | Neyi Doğrular | Neden Gürültü | Öneri |
|------|-----------|-----------------|----------------|-----|
| 20 | `SecurityModel_DocumentsSupportedVerificationAndResolvedSoftLockGap` | `Assert.DoesNotContain("JsignVerificationTool")`, `"osslsigncode is not included in V1"` | Pozitif assert'ler ("osslsigncode", "dotnet nuget verify") yeterlidir. Negatif assert'ler dokümanlara eski uyarıların geri gelmesini engelliyordu — arkeoloji. | **DELETE** (yalnız negatif assert'ler) |
| 31 | `TrustStoreGuide_DocumentsEndToEndVerificationSemantics` | `Assert.DoesNotContain("Current Verification Limitation")` | Arkaik dokümantasyon uyarısı. | **DELETE** (yalnız negatif assert) |
| 42 | `Sbom_ListsWorkerVerifierDependencies` | `Assert.DoesNotContain("osslsigncode is NOT included in V1.")` | Aynı desen. | **DELETE** (yalnız negatif assert) |

#### PersistenceDomainTests.cs

| Satır | Test Adı | Neyi Doğrular | Neden Gürültü | Öneri |
|------|-----------|-----------------|----------------|-----|
| 186 | `SigningJobStatus_SignedAndVerifiedAreNotEnumValues` | `Assert.DoesNotContain("Signed")`, `Assert.DoesNotContain("Verified")` | Kod tabanında hiç bulunmamış eski enum değerlerini doğrular. Durum makinesi iyi tanımlıdır ve davranışsal testlerle başka yerde doğrulanır. Gerileme riski yoktur. | **DELETE** |

#### SecurityAuthTests.cs

| Satır | Test Adı | Neyi Doğrular | Neden Gürültü | Öneri |
|------|-----------|-----------------|----------------|-----|
| 448 | `MfaPolicy_InterfaceDoesNotContainPerSignOrPerRequestMethods` | Arayüz metodlarında `Assert.DoesNotContain("PerSign")`, `"PerRequest"` | Terk edilmiş bir tasarım kararını doğrular (imza başına MFA hiç uygulanmadı). Gerçek kaynak doğrusu arayüz kontratının kendisidir. | **DELETE** |
| 574 | `LdapLoginPolicy_InterfaceDoesNotContainAutoProvisionMethods` | `Assert.DoesNotContain("AutoProvision")`, `"Provision"` | Aynı desen — terk edilmiş tasarım kararı. Gerçekçi bir gerileme yolu yoktur. | **DELETE** |

### 2.2 KEEP — Güvenlik açısından önemli gerileme korumaları

Bu `DoesNotContain` assert'leri GERÇEK güvenlik gerilemelerine karşı korur.

#### SecurityAuthTests.cs

| Satır | Test Adı | Öneri |
|------|-----------|-----|
| 55 | `ApiClient_CreationDoesNotStorePlaintextKey` (ima edilen) — istemci özelliklerinde `Assert.DoesNotContain("PlaintextKey")`, `"ApiKey"` | **KEEP** |
| 63 | `ApiKeyCreation_KeyHashDoesNotContainPlaintext` — hash != düz metin | **KEEP** |
| 238 | `ApiKeyRotation_DoesNotKeepOldPlaintext` | **KEEP** |
| 871 | `Program_DoesNotGloballyRequireAuthorization` — `Assert.DoesNotContain(".RequireAuthorization()")` | **KEEP** |
| 2410 | Parola sıfırlama kodu hash'i düz metin içermez | **KEEP** |
| 3425 | Audit olayındaki `SanitizedData` API anahtarı içermez | **KEEP** |
| 3682 | ApiScope claim'i yanlış kapsama sızmaz | **KEEP** |

#### MigrationSafetyTests.cs

| Satır | Test Adı | Öneri |
|------|-----------|-----|
| 169 | `Migration_DoesNotContainPinColumns` — kolon tanımlarında Pin/pin | **KEEP** |
| 310 | `KeyAccessState_RawDetails_IsNotPersisted` — `Assert.DoesNotContain("RawDetails")` | **KEEP** |
| 198 | `Migration_StatusColumn_IsString` — `Assert.DoesNotContain("HasColumnType(\"integer\")")` | **KEEP** |

#### PersistenceDomainTests.cs

| Satır | Test Adı | Öneri |
|------|-----------|-----|
| 224 | KeyAccessState temizliği — `Assert.DoesNotContain("CKR_SESSION_HANDLE_INVALID")` | **KEEP** |
| 336-370 | `AuditEvent.Sanitize()` pin, secret, privateKey, fileContent, requestBody alanlarını kaldırır — 6 testin tamamı | **KEEP** |

#### DeploymentAndDocsTests.cs

| Satır | Test Adı | Öneri |
|------|-----------|-----|
| 480 | `Dockerfile_HasJsignSha256Arg_NotPlaceholderChecksum` — yer tutucu hash yok | **KEEP** |
| 516 | Jsign SHA256 tamamen sıfır olmamalıdır (kurcalama koruması) | **KEEP** |

### 2.3 REFACTOR — Dosya taramasından davranışsal teste dönüştürme

| Satır | Test Adı | Dosya | Öneri |
|------|-----------|------|-----|
| 140 | `ComposeFile_WorkerDoesNotExposePublicPort` | DeploymentAndDocsTests.cs | Anlamlı güvenlik kontrolü ama string taramasıyla yapılmış. YAML deserialize + port yokluğu assert'i kullanılmalı. |
| 172 | `ComposeFile_WorkerDoesNotDefaultPrivileged` | DeploymentAndDocsTests.cs | Aynı. |
| 209 | `ComposeFile_WebDoesNotHavePinMount` | DeploymentAndDocsTests.cs | Aynı — yapısal olmalı, string tabanlı değil. |
| 217 | `ComposeFile_WebDoesNotHavePkcs11Mount` | DeploymentAndDocsTests.cs | Aynı. |
| 228 | `ComposeFile_WebDoesNotReferenceJsign` | DeploymentAndDocsTests.cs | Aynı. |
| 755, 782, 796, 2613 | `*_DoesNotHaveAuthorizeAttribute` testleri (4x) | SecurityAuthTests.cs | Attribute, string taraması yerine sayfa türü üzerinde reflection ile kontrol edilmeli. |

---

## 3. Kategori 2 — UI kontrat testleri (File.ReadAllText string eşleştirme)

`.razor`/`.cs` dosyalarını okuyup render/davranış yerine string varlığı/yokluğu doğrulayan testler. Kırılgandırlar — işaretleme, CSS sınıf adları veya metindeki herhangi bir refactor, gerçek bir davranış değişikliği olmadan testi kırar.

### 3.1 Ağır string taraması testleri (REFACTOR-to-behavioral)

#### UiLayoutSeparationTests.cs — ~30 test, TAMAMI string taraması

**En gürültülü testler:**

| Test | Ne Yapar | Öneri |
|------|-------------|-----|
| `NavMenu_HasAuthenticatedUserLinks` (Razor işaretlemesi üzerinde 7 assert) | Nav bağlantılarının string olarak var olduğunu doğrular | **REFACTOR**: Sayfayı render et, bağlantı varlığını render edilmiş HTML üzerinden doğrula |
| `NavMenu_AuthenticatedLinksInsideFirstAuthorizeView` | AuthorizeView blokları için string indeks avı | **REFACTOR**: Kimliği doğrulanmış bağlamla render et, bağlantıların görünür olduğunu doğrula |
| `NavMenu_AdminLinksWrappedInInteractiveAdminPolicy` | Admin bağlantılarını Razor string'lerinde doğrular | **REFACTOR**: Admin bağlamıyla render et |
| `NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole` (10 assert) | Href rotaları için 10 kez `Assert.Contains` | **REFACTOR**: NavMenu'yü parse et, tüm Href değerlerini çıkar, listeyi karşılaştır |
| `NavMenu_UsesConsolidatedBackupRouteWithoutDuplicateRestoreLink` | Href rotaları için string eşleştirme | **REFACTOR**: Yukarıdakiyle aynı |
| `NavMenu_AdminSectionNotVisibleToUnauthenticated` | Admin bağlantılarının public bölümde olmadığını doğrulamak için string indeks matematiği | **REFACTOR**: Kimliksiz render et, admin bağlantılarının yokluğunu doğrula |
| `NavMenu_UserLinksUnderInteractiveUserPolicy` | String indeks matematiği | **REFACTOR**: Kullanıcı bağlamıyla render et |
| `SignPage_ProvidesInteractiveUploadAndKeepsApiDocumentation` (8 assert) | Blazor bileşen bağlamalarını, metod adlarını, API URL'lerini string olarak doğrular | **REFACTOR**: Bileşen render testi |
| `PublicPage_UsesPublicLayout` (Theory, 7x InlineData) | Dosya başına `Assert.Contains("@layout PublicLayout")` | **KEEP**: Layout kalıtımı anlamlı bir mimari kontrattır |
| `AdminPage_DoesNotOverrideLayout` (Theory, 7x InlineData) | Admin sayfası başına `Assert.DoesNotContain("@layout")` | **REFACTOR**: Dosya içeriği yerine render edilen layout hiyerarşisiyle doğrula |
| `DashboardPage_UsesInteractiveUserPolicy` | "InteractiveUserPolicy" string içeriyor mu | **REFACTOR**: Render testi |
| `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` | 7x Contains + 2x DoesNotContain | **REFACTOR**: Render et + istatistiklerin görünürlüğünü doğrula |
| `MainLayout_AccountMenuProvidesProfileAndLogout` | CSS sınıfı + Href string eşleştirme | **REFACTOR**: Layout'u render et, menüyü role göre bul |
| `MainLayout_MainContentReservesAppBarSpace` | CSS sınıfı string eşleştirme (`pt-18 pt-sm-20 pb-6`) | **REFACTOR**: Fazla kırılgan — CSS sınıfları tasarım iterasyonlarıyla değişir |
| `PublicLayout_MainContentReservesAppBarSpace` | CSS sınıfı string eşleştirme | **REFACTOR**: Aynı |
| `AccountMenuTargetsHaveRoutedPages` | `@page "/profile"` + `MapGet("/auth/signout")` string'leri | **KEEP**: Rota varlığı anlamlı bir kontrattır |
| `ApiDocsPage_UsesInteractiveUserPolicy` | String eşleştirme | **REFACTOR** |
| `ApiDocsPage_DoesNotUseArtifactTypeFormField` | Negatif string assert | **DELETE**: Arkeoloji — kaldırılmış form alanı |
| `ApiDocsPage_DoesNotContainHealthEndpoint` | Negatif string assert | **DELETE**: Arkeoloji |
| `ApiDocsPage_UsesJobIdNotExternalJobId` | jobId ile externalJobId için string eşleştirme | **REFACTOR**: Gerçek bir API alan adlandırma kararıysa tut ama API şeması üzerinden doğrula |
| `SignPage_UsesInteractiveUserPolicy` | String eşleştirme | **REFACTOR** |
| `SignPage_AdminApiClientLinkGuarded` | String eşleştirme | **REFACTOR** |
| `SignPage_UsesJobIdNotExternalJobId` | String eşleştirme | **REFACTOR** |
| `RequestsPage_*` (4 test) | Tümü Request sayfası içeriğinde string taraması | **REFACTOR**: Davranışsal sayfa testleri |
| `Login_PasswordSuccessRedirectsToDashboard` | Yönlendirme URL'i string içeriyor mu | **KEEP**: Yönlendirme hedefi anlamlı bir rotalama kontratıdır |
| `Login_RecoveryCodeRedirectsToMfaReenroll` | Aynı | **KEEP** |
| `EnterActions_AreScopedToInputsWithImmediateBinding` (Theory, 4x) | MudTextField içinde @onkeydown için regex taraması | **REFACTOR**: Bileşen render'ı + olay bağlama davranışının doğrulanması |
| `Login_RecoveryCodeEnterUsesRecoveryCodeAction` | MudTextField + bağlama + code-behind metodu için regex eşleştirme | **REFACTOR**: Davranışsal |
| `MfaReenroll_GeneratesPngQrCodeDataUri` | QR üretim kodu string içeriyor mu | **REFACTOR**: Bileşende QR görselinin render edildiğini doğrula |
| `MfaReenroll_ContinueToApplicationRefreshesMfaSession` | Endpoint string içeriyor mu | **KEEP**: Endpoint rotası anlamlı bir kontrattır |
| `Program_ProvidesMfaReenrollmentCompletionEndpoint` | MapGet rotası string içeriyor mu | **KEEP**: Rota varlığı anlamlıdır |
| `App_ProvidesCustomReconnectModalInsteadOfFrameworkShadowDomFallback` | App.razor içinde string taraması | **REFACTOR**: ReconnectModal'ın çalışma zamanında render edildiğini doğrula |
| `ReconnectModal_CoversEveryDotNet10ReconnectState` (3 dosya okuması, 11 assert) | .razor, .razor.css, .razor.js içinde string taraması | **KEEP**: Modal durum kapsamı Blazor circuit dayanıklılığı için kritiktir |
| `ReconnectModal_UsesPersistedMudBlazorThemeForLightAndDarkModes` | CSS değişken taraması | **KEEP**: Tema entegrasyonu gerçek bir kontrattır |
| `ReconnectModal_CannotBeDismissedByUserCloseRequest` | HTML attribute + JS string taraması | **REFACTOR**: Gerçek dismiss davranışını test et |
| `ReconnectModal_RemovesContainerFocusRingButKeepsButtonFocusIndicator` | CSS string taraması | **REFACTOR**: Fazla kırılgan |
| `RecoveryCodeSetup_UsesConsistentPresentation` (Theory, 2x) | Emoji `📋` / `✅` negatif assert'leri + çok sayıda MudBlazor attribute string kontrolü | **REFACTOR**: Bileşen render testi |

#### HardwareTokenStatusUiContractTests.cs — ~5 test

| Test | Öneri |
|------|-----|
| `HardwareTokenStatusCard_ContainsContract` | **REFACTOR**: Bileşeni render et, içeriği doğrula |
| `WorkerProgram_MapsTokenStatusEndpoint` | **KEEP**: Endpoint rota kontratı anlamlıdır |
| `AdminHealthTokenModal_UsesStructuredStatesAndRequiredRows` | **REFACTOR**: Health modal'ını render et, satırları DOM üzerinden doğrula |
| `HealthDetailsDialog_RendersSecondaryReasonsAndLockedInstances` | **REFACTOR**: Render testi |
| `TokensPage_AlwaysRendersSingleTokenAddButtonAndFiveStepWizard` | **REFACTOR**: Token sihirbazını render et |

#### AdminManagementUiContractTests.cs — ~3 test

| Test | Öneri |
|------|-----|
| `Program_RegistersAdminManagementServices` | **KEEP**: DI kaydı kritik altyapıdır |
| `UsersPage_UsesManagementServiceForEnableAndRoleMutations` | **REFACTOR**: Davranışsal sayfa testi |
| `SigningAssignmentsPage_ProvidesCreateAndUpdateManagementFlow` | **REFACTOR**: Davranışsal sayfa testi |

#### AdminJobsDetailsUiContractTests.cs — ~2 test

| Test | Öneri |
|------|-----|
| `FailureDetail_*` testleri | **REFACTOR**: FailureDetail'in kullanıcı bağlamında değil yalnız admin bağlamında gösterildiğini davranışsal testle doğrula |

#### DeploymentAndDocsTests.cs — ~35+ test (çeşitli sınıflar)

| Test Grubu | Test | Öneri |
|------------|-------|-----|
| `DockerComposeFileTests` | ~15 test; servis adları, mount'lar ve volume'ler taranır | **REFACTOR**: YAML parse + yapısal kontroller |
| `RequiredDocFilesExistTests` | 1 test | **REFACTOR**: Dosya varlık kontrolü uygun; içerik kontrolü yapısal olmalı |
| `WebProgramBlazorMappingTests` | 2 test | **KEEP**: Assembly referansı + tür varlığı yapısal kontrollerdir |
| `ApiDocContentTests` | 3 test | **DELETE**: Tümü kaldırılmış alanlar üzerinde negatif assert |
| `WorkerDockerfileJsignChecksumTests` | 6 test | **KEEP**: Jsign SHA256 bütünlük kontrolleri güvenlik açısından önemlidir; yapılandırılmış Dockerfile parser kullanılmalı |
| `DockerComposeProdTests` | ~8 test | **REFACTOR**: YAML parse |

#### VerificationDeploymentDocumentationTests.cs — 3 test

| Test | Öneri |
|------|-----|
| 3 testin tamamı | **REFACTOR**: Doküman kontratları için ham string eşleştirme yerine Markdown parse |

---

## 4. Kategori 3 — Yinelenen kapsam

### 4.1 Admin Console & Token Review kaldırma — üçlü kapsam

Üç test aynı kavramsal değişikliği farklı açılardan doğruluyordu:
- `NavMenu_DoesNotExposeRemovedAdminConsole` (UiLayoutSeparationTests:95-101)
- `DashboardPage_ShowsStatisticsInsteadOfNavigationCopy` negatif assert'leri (UiLayoutSeparationTests:270-271)
- `AdminConsolePage_IsRemoved` (UiLayoutSeparationTests:275-285)

**Öneri:** Admin navigasyonunun doğru render edildiğini doğrulayan TEK davranışsal testi tutun (`NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole` bunu zaten yapıyor). Negatif assert'leri silin.

### 4.2 "Web, Jsign'e referans vermez" — üçlü kapsam

- `ProgramCs_DoesNotReferenceWorkerJsignAssembly` (reflection ile assembly referansı)
- `ProgramCs_DoesNotContainForbiddenWorkerReferences` (6 kez string taraması)
- `ComposeFile_WebDoesNotReferenceJsign` (YAML string taraması)

**Öneri:** `ProgramCs_DoesNotReferenceWorkerJsignAssembly` kalsın (yapısal). Diğer ikisi silinsin.

### 4.3 Kaldırılmış API alanları — üçlü kapsam

- `ApiDoc_DoesNotContainDownloadAvailable`
- `ApiDoc_DoesNotContainDownloadUrl`
- `ApiDoc_DoesNotContainSignAndWait`

**Öneri:** Üçünü de silin. API spesifikasyonu doğruluk kaynağıdır.

### 4.4 "ArticleType" form alanı kaldırma — ikili kapsam

- `ApiDocsPage_DoesNotUseArtifactTypeFormField` (UiLayoutSeparationTests:332-339)
- `ApiDocsPage_DoesNotContainHealthEndpoint` (UiLayoutSeparationTests:342-347)

**Öneri:** İkisini de silin. Arkeoloji.

### 4.5 MFA/LDAP terk edilmiş arayüz — ikili kapsam

- `MfaPolicy_InterfaceDoesNotContainPerSignOrPerRequestMethods`
- `LdapLoginPolicy_DoesNotContainAutoProvisionMethods`

**Öneri:** İkisini de silin.

### 4.6 NavMenu yetkilendirme yapısı — üçlü kapsam

- `NavMenu_AdminSectionNotVisibleToUnauthenticated` (string indeks tabanlı)
- `NavMenu_AdminLinksWrappedInInteractiveAdminPolicy` (string varlık tabanlı)
- `NavMenu_UserLinksUnderInteractiveUserPolicy` (string indeks tabanlı)

**Öneri:** Tek davranışsal testte birleştirin: NavMenu'yü kimliksiz, kullanıcı ve admin bağlamlarında render edip doğru bağlantı görünürlüğünü doğrulayın.

### 4.7 Compose dosyası negatif assert'leri — beşli kapsam

- `ComposeFile_WorkerDoesNotExposePublicPort`
- `ComposeFile_WorkerDoesNotDefaultPrivileged`
- `ComposeFile_WebDoesNotHavePinMount`
- `ComposeFile_WebDoesNotHavePkcs11Mount`
- `ComposeFile_WebDoesNotReferenceJsign`

**Öneri:** Tek yapısal testte birleştirin: docker-compose.yml'i parse edip worker ve web bölümlerinin doğru yapıda olduğunu doğrulayın.

### 4.8 Auth attribute kontrolleri — dörtlü kapsam

- `LoginPage_DoesNotHaveAuthorizeAttribute`
- `AccessDeniedPage_DoesNotHaveAuthorizeAttribute`
- `MfaReenrollPage_DoesNotHaveAuthorizeAttribute`
- `PasswordResetPage_DoesNotHaveAuthorizeAttribute`

**Öneri:** Tek parametreli testte birleştirin: sayfa türleriyle Theory, reflection ile `[Authorize]` attribute'unun yokluğunu doğrulasın.

---

## 5. Özet tablo

### Kaldırma/değişiklik önerilen testler

| Kategori | Aksiyon | Sayı |
|----------|--------|:-----:|
| Terk edilmiş karar assert'leri | **DELETE** | ~25 |
| Terk edilmiş karar assert'leri | **REFACTOR-to-behavioral** | ~15 |
| Terk edilmiş karar assert'leri | **KEEP** | ~12 |
| UI kontrat testleri (string taraması) | **REFACTOR-to-behavioral** | ~50 |
| UI kontrat testleri (string taraması) | **KEEP** (anlamlı kontrat) | ~20 |
| Yinelenen kapsam | **DELETE** | ~15 |
| Yinelenen kapsam | **MERGE** | ~5 |

### En çok arkeolojik gürültü içeren dosyalar

| Dosya | Test | Gürültü Düzeyi |
|------|:-----:|-------------|
| `UiLayoutSeparationTests.cs` | ~35 | **HIGH** — %90 string taraması, %25 arkeoloji |
| `DeploymentAndDocsTests.cs` | ~65 | **HIGH** — %40 string taraması, %15 arkeoloji |
| `SecurityAuthTests.cs` | ~100+ | **MEDIUM** — %10 arkeoloji, çoğunlukla davranışsal |
| `VerificationDeploymentDocumentationTests.cs` | 3 | **HIGH** — %100 arkeoloji + string taraması |
| `HardwareTokenStatusUiContractTests.cs` | ~8 | **MEDIUM** — çoğunlukla string taraması, dönüştürülebilir |
| `AdminManagementUiContractTests.cs` | ~3 | **LOW** — karışık, bazıları tutulmalı |
| `AdminJobsDetailsUiContractTests.cs` | ~2 | **LOW** |
| `MigrationSafetyTests.cs` | ~15 | **LOW** — iyi yapılandırılmış, güvenlik odaklı |
| `PersistenceDomainTests.cs` | ~30 | **LOW** — 1 arkeoloji bulgusu |
| `MfaSharedComponentRenderTests.cs` | ~6 | **LOW** — çoğunlukla davranışsal |

---

## 6. Önerilen uygulama sırası

1. **Phase 1 — Yalnız arkeolojiyi sil** (en düşük risk, ~25 test)
   - Bu raporda DELETE işaretli tüm testleri kaldır
   - Davranışsal etkisi sıfır ~25 testin kaldırılması bekleniyordu
   - Yan hasar olmadığını doğrulamak için kalan paketi build edip çalıştır

2. **Phase 2 — Yinelenen kapsamı birleştir** (~15 test → ~5)
   - 4 auth-attribute kontrolünü 1 parametreli testte birleştir
   - 5 compose-file negatif assert'ini 1 yapısal testte birleştir
   - 3 NavMenu auth-yapısı testini 1 davranışsal testte birleştir

3. **Phase 3 — UI kontrat testlerini davranışsala dönüştür** (~50 test)
   - En yüksek efor, en yüksek fayda
   - String tarama testlerini Blazor bileşen render testlerine (bUnit) çevir
   - Her sayfa uygun auth bağlamlarıyla render-test edilir
   - CSS sınıfı/işaretleme string eşleştirmesinin kırılganlığını ortadan kaldır

4. **Phase 4 — Compose/doküman testlerini yapısal parse'a dönüştür** (~20 test)
   - Docker-compose dosyalarını string taraması yerine YAML parse et
   - Doküman dosyalarını ham string eşleştirmesi yerine Markdown parse et

### Net etki tahmini

```
Before: ~1400 tests
Phase 1: -25  = 1375
Phase 2: -10 (net after merge) = 1365
Phase 3: No net change (refactor, not delete)
Phase 4: No net change (refactor, not delete)
After:  ~1365 tests (~35 fewer, dramatically less fragile)
```

---

## 7. Risk değerlendirmesi

| Risk | Düzey | Azaltım |
|------|:-----:|------------|
| Güvenlik açısından önemli negatif assert'i silmek | **LOW** | KEEP işaretli tüm testlerin güvenlik açısından önemli olduğu elle doğrulanmıştı |
| String tarama testinin silinmesinin gerçek bir gerilemeyi gizlemesi | **LOW** | Davranışsal karşılıklar aynı gerilemeleri daha güvenilir yakalar |
| Phase 3 refactor kapsam kayması | **MEDIUM** | Ayrı bir köprü görevi olarak ele alın; önce phase 1+2 |
| bUnit geçiş karmaşıklığı | **MEDIUM** | Bazı sayfalar MudBlazor 8 kullanır; bileşen render'ı test DI'ında MudBlazor servis kaydı gerektirir |

---

*Rapor Hermes Kanban worker-2 tarafından üretilmiştir. Yalnız analizdir — hiçbir kod değiştirilmemiştir.*
