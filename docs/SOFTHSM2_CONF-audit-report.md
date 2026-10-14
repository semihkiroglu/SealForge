# SOFTHSM2_CONF denetim raporu
## SealForge test paketi — süreç geneli ortam değişkeni analizi

> **Tarihsel arşiv kaydı — güncel durumu anlatmaz.** Envanterler, satır numaraları, yarış analizleri, öneriler ve kontrol listesi 2026-07-31 tarihli statik incelemeye aittir.
>
> **Oluşturulma:** 2026-07-31 (worker-2, task `t_916a2475`)
> **Kapsam:** SealForge reposunun tamamı (`/home/ubuntu/Projects/SealForge`)
> **Amaç:** `SOFTHSM2_CONF` üzerindeki her mutasyonu/bağımlılığı belirlemek, fixture yaşam döngülerini belgelemek, yarış pencerelerini işaretlemek, izolasyon noktaları önermek
> **Dosya commit'i:** `182778477e626e2df1310c28b2616cf33cf4c6ea`

---

## Güncel durum (dar kapsamlı uzlaştırma, 2026-10-14)

Bu bölüm, tarihsel raporu güncel kaynakla dar kapsamda karşılaştırır; aşağıdaki bölümlerin yerini almaz.

- **R1 (süreç geneli okuma) artık güncel değildir.** `tests/SealForge.Tests/SoftHsmSigningTool.cs`, `tests/SealForge.Tests/SoftHsmSigningToolTests.cs` ve `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` bu dalda (`38de517`) silinmiştir; raporda işaretlenen `IsAvailable()` bulgusu güncel ağaçta yoktur. R1'in "kaldır veya parametreleştir" önerisi, dosyanın tamamen silinmesiyle kapanmıştır.
- **Alt süreç çağrıları hedefe özel ortam değişkeni kullanmaya devam eder.** `SOFTHSM2_CONF`, her alt sürece açıkça verilir (`ProcessStartInfo.Environment["SOFTHSM2_CONF"] = ...` / env sözlükleri). Güncel örnekler: `tests/SealForge.Tests/SoftHsmTokenFixture.cs`, `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs`, `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs`, `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmPkcs11TestToken.cs`, `tests/SealForge.Tests/AuthenticatedTokenInventoryTests.cs`, `tests/SealForge.Tests/Pkcs11ExactTargetValidationTests.cs`, `tests/SealForge.Tests/Pkcs11StatusProbeIntegrationTests.cs`.
- **Yerleşik (in-process) PKCS#11 testleri bilinçli, kapsamı serileştirilmiş bir süreç geneli kapı kullanır.** `SoftHsmPkcs11TestToken`, libsofthsm2 konfigürasyonu `C_Initialize` sırasında `getenv()` ile okuduğu için hem yönetilen `Environment.SetEnvironmentVariable` hem de native `setenv` uygular; `DisposeAsync` önceki değeri geri yükler. Bu kapı, sahibi xUnit koleksiyonuyla (`SoftHsmColl`, `[CollectionDefinition(nameof(SoftHsmColl), DisableParallelization = true)]`) serileştirilir; kullanan test sınıfları `[Collection("SoftHsmColl")]` taşır. Dolayısıyla "süreç geneli mutasyon tamamen kaldırıldı" biçimindeki koşulsuz ifade güncel kaynakla uyuşmaz; mevcut tasarım kasıtlı, serileştirilmiş ve geri yüklemeli bir kapsamdır.
- **Atlamalar sessiz değildir.** `SoftHsmE2EFactAttribute`, E2E önkoşulları eksikse gerekçeli `SKIP` üretir; paket imzalama hattı çalıştırılmadan yeşil rapor üretilmez.
- Betik kapsamlı export'lar ve CI akışı sürer: `tests/ci/smoke-test-softhsm.sh` kendi kabuğunda export eder; `.github/workflows/test.yml` `setup.sh` çıktısını `eval` eder.
- Güncel test doğrulaması ve kapsamı için referans [testing.md](testing.md) dosyasıdır. Test sayıları bu dokümanda sabitlenmez; her doğrulama koşumunun kendi çıktısından okunur. Bu nedenle raporun kapanışındaki eski toplu test sayısı iddiası kaldırılmıştır.

Aşağıdaki bölümler 2026-07-31 tarihli denetimin tarihsel kaydıdır: dosya/satır numaraları ve envanter o revizyona aittir; öneriler ve kontrol listesi güncel eylem ya da blocker listesi değildir.

---

## 1. Yönetici özeti

Test paketi, süreç geneli `SOFTHSM2_CONF` mutasyonlarını ortadan kaldıracak şekilde yeniden düzenlenmişti. Tüm fixture'lar konfigürasyon yolunu her alt sürece `ProcessStartInfo.Environment` üzerinden geçiriyordu — paralel xUnit yürütmesi için doğru izolasyon deseni.

**Geriye bir gerçek sorun kalıyordu:** `SoftHsmSigningTool.IsAvailable()`, *süreç geneli* ortam değişkenini okuyordu. Mevcut paradigmada (kimsenin bu değişkeni ayarlamadığı durumda) her zaman `false` dönüyordu — yani kendini etkisiz kılıyordu. Bunun ya kaldırılması ya da açık bir konfigürasyon yolu parametresi alacak şekilde değiştirilmesi gerekiyordu.

**Yeni production kod değişikliği gerekmiyordu.** Aşağıdaki öneriler hedefli ve düşük riskliydi.

---

## 2. SOFTHSM2_CONF referans envanteri

### 2.1 Süreç geneli ENV OKUMASI (⚠️ SORUN)

| # | Dosya | Satır | Kod | Risk |
|---|------|------|------|------|
| R1 | `tests/SealForge.Tests/SoftHsmSigningTool.cs` | 98 | `Environment.GetEnvironmentVariable("SOFTHSM2_CONF")` | YÜKSEK — `IsAvailable()` içinde süreç geneli durumu okur. Mevcut paradigmada (kimse ayarlamadığı için) her zaman `false` döner. |

### 2.2 Alt süreç başına ENV AYARI (GÜVENLİ)

| # | Dosya | Satır | Kod | Desen |
|---|------|------|------|---------|
| S1 | `tests/SealForge.Tests/SoftHsmTokenFixture.cs` | 85 | `psi.Environment["SOFTHSM2_CONF"] = SofthsmConf` | `DetectSlotAsync()` içinde alt süreç başına |
| S2 | `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs` | 222 | `env["SOFTHSM2_CONF"] = _softhsmConf` | `RunJsignAsync()` içinde alt süreç başına |
| S3 | `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs` | 335 | `env["SOFTHSM2_CONF"] = _softhsmConf` | `DetectSoftHsmSlot()` içinde alt süreç başına |
| S4 | `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` | 31 | `startInfo.Environment["SOFTHSM2_CONF"] = token.ConfigurationPath` | `SelectKeyAsync()` içinde alt süreç başına |
| S5 | `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` | 92 | `startInfo.Environment["SOFTHSM2_CONF"] = session.ConfigurationPath` | `CreateAsync()` içinde alt süreç başına |
| S6 | `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs` | 109 | `env["SOFTHSM2_CONF"] = _hsm.Softhsm2Conf` | `CanSignWithJsign_IfAvailable()` içinde alt süreç başına |
| S7 | `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs` | 137 | `env["SOFTHSM2_CONF"] = _hsm.Softhsm2Conf` | `RunPkcs11Tool()` içinde alt süreç başına |

### 2.3 Kabuk betiği ENV EXPORT'u (BETİK KAPSAMLI, GÜVENLİ)

| # | Dosya | Satır | Kod |
|---|------|------|------|
| SH1 | `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | 48 | `export SOFTHSM2_CONF="$CONF_FILE"` |
| SH2 | `tests/ci/smoke-test-softhsm.sh` | 54 | `export SOFTHSM2_CONF="$CONF_FILE"` |

İkisi de yalnızca kendi kabuk süreçlerinde export eder (`Process.Start` ile çağrılır), üst .NET test sürecini hiç etkilemez. **GÜVENLİ.**

### 2.4 CI workflow'u (JOB KAPSAMLI)

| # | Dosya | Satır | Kod |
|---|------|------|------|
| CI1 | `.github/workflows/test.yml` | 74 | `eval "$(bash setup.sh)"` — CI job ortamında SOFTHSM2_CONF'u ayarlar |

CI, job düzeyinde seri çalışır — paralel test kaygısı yoktur. Değişken sonraki adımlarda (`dotnet test`) ayarlı kalır. Bu, CI'da `SoftHsmSigningTool.IsAvailable()`'ın `true` dönmesi anlamına gelir — bu ortam değişkeni olmadan yapılan tek tek test koşumlarının `false` göreceği gerçeğini maskeler.

### 2.5 Dokümantasyon / yapılandırma referansları (KOD ETKİSİ YOK)

| # | Dosya | Satırlar |
|---|------|-------|
| D1 | `docs/development.md` | 177, 219, 238, 296, 371, 691, 796, 874, 966, 997 |
| D2 | `.env.example` | 18 |
| D3 | `tests/SealForge.Tests/Infrastructure/SoftHsm/README.md` | 13 |

Bunlar örnek, yorum ve dokümantasyondur — çalışma zamanı mutasyonu yoktur.

---

## 3. Fixture envanteri — yaşam döngüleri, koleksiyonlar, paralelleştirme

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

### 3.3 Test sınıfı: `SoftHsmSigningE2ETests`

```
File:      tests/SealForge.Tests/SoftHsmSigningE2ETests.cs
Collection: SoftHsmColl [CollectionDefinition(nameof(SoftHsmColl), DisableParallelization = true)]
Lifetime:  IAsyncLifetime (InitializeAsync → tests → DisposeAsync)
Token dir: /tmp/softhsm-e2e-{Guid.NewGuid()}
CONF path: {_tokenDir}/softhsm2.conf (line 54)
Mutation:  NONE — explicit comments at lines 94-96
Race safe: YES — serialized collection, per-subprocess env
```

### 3.4 Test sınıfı: `SoftHsmTokenSigningTests`

```
File:      tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs
Collection: SoftHsmColl [Collection("SoftHsmColl")]
Lifetime:  IAsyncLifetime (uses SoftHsmTokenFixture internally)
CONF path: Via SoftHsmTokenFixture
Mutation:  NONE — per-subprocess env dict
Race safe: YES — serialized collection (same SoftHsmColl)
```

### 3.5 Test sınıfı: `Pkcs11KeyAccessProviderSessionTests`

```
File:      tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs
Collection: NONE (default collection — RUNS IN PARALLEL with other default tests)
Lifetime:  Per-test (no IAsyncLifetime, creates/disposes SoftHsmSession per test)
Token dir: /tmp/sealforge-pkcs11-session-{Guid.NewGuid()}
Mutation:  NONE — per-subprocess env on ProcessStartInfo
Race safe: YES — unique temp dir, per-subprocess env
```

NOT: Bu sınıf `SoftHsmColl` içinde değildir. Diğer varsayılan testlerle birlikte varsayılan paralel koleksiyonda çalışır. Benzersiz dizinlerle izole token'lar oluşturduğu için bu güvenliydi — ancak bu, `softhsm2-util`'in hem bu sınıftan hem de `SoftHsmColl`'dan eşzamanlı çağrılabileceği anlamına gelir. İkisi de alt süreçlere açık `SOFTHSM2_CONF` geçirdiği için bu güvenliydi.

### 3.6 Test sınıfı: `SoftHsmSigningToolTests`

```
File:      tests/SealForge.Tests/SoftHsmSigningToolTests.cs
Collection: NONE (default collection — RUNS IN PARALLEL)
Lifetime:  Per-test (no fixture, pure unit tests)
Mutation:  Calls IsAvailable() at line 87 which reads process-wide SOFTHSM2_CONF (R1)
Race safe: CONDITIONAL — the IsAvailable() call reads global state. In current paradigm (no process-wide set) it returns false — benign. But if CI sets it, IsAvailable() returns true and the test verifies the return is non-throwing — still benign.
```

---

## 4. Koleksiyon haritası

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

**Koleksiyonlar arası paralellik:** `SoftHsmColl` kendi içinde seri çalışır ama varsayılan koleksiyonla paraleldir. Bu kasıtlıdır ve güvenlidir çünkü:
- `SoftHsmColl` kendi token dizinini oluşturur (`/tmp/softhsm-e2e-*`)
- `Pkcs11KeyAccessProviderSessionTests` kendi token dizinini oluşturur (`/tmp/sealforge-pkcs11-session-*`)
- İkisi de her alt sürece açık `SOFTHSM2_CONF` geçirir
- Paylaşılan disk durumu ve paylaşılan env durumu yoktur

---

## 5. Yarış penceresi analizi

### 5.1 KRİTİK: `SoftHsmSigningTool.IsAvailable()` (R1)

**Konum:** `tests/SealForge.Tests/SoftHsmSigningTool.cs:98`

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

**Sorun:** Bu kod *süreç geneli* ortam değişkenini okur. Yeni paradigmada (testlerin hiç ayarlamadığı durumda) her zaman `false` döner — yani yöntem fiilen etkisizdir. Ancak:

- **CI**'da (`test.yml` satır 74), `eval "$(bash setup.sh)"` CI adımının kabuğunda SOFTHSM2_CONF'u ayarlar. Sonraki `dotnet test` adımı bu ortamı devralır; böylece `IsAvailable()` CI'da `true` döner — ancak bu yöntemi kullanmayan tekil test sınıfları etkilenmez, çünkü konfigürasyonu alt süreç başına geçirirler.
- Elle `export` yapılmayan **yerel geliştirmede**, `IsAvailable()` `false` döner — buna göre kapılanan testler çalışmaz.
- Hiçbir test ön koşul olarak `SoftHsmSigningTool.IsAvailable()` üzerine kapılanmıyordu. Yalnızca `SoftHsmSigningToolTests` onu throw etmediğini kontrol etmek için çağırıyordu (satır 87).

**Şiddet:** DÜŞÜK. Yöntem yanıltıcıdır ve davranışı ortama bağımlıdır, ama test hatalarına veya yanlış sonuçlara yol açmaz. Bir tasarım kokusudur.

**Öneri:** İkisinden biri:
1. `IsAvailable()` tamamen kaldırılsın (gerçek test kapılamasında kullanılmıyorsa), VEYA
2. Açık bir konfigürasyon yolu parametresi alacak şekilde değiştirilsin: `IsAvailable(string softhsmConfPath)`

### 5.2 ZARARSIZ: İki paralel `softhsm2-util` çağrısı

`Pkcs11KeyAccessProviderSessionTests` (varsayılan koleksiyon, paralel) ile `SoftHsmColl` testleri aynı anda çalıştığında `softhsm2-util --init-token` paralel çağrılır. İkisi de alt süreç ortamlarında açık `SOFTHSM2_CONF` geçirdiği için farklı token dizinlerini hedeflerler. **Yarış yok.**

### 5.3 ZARARSIZ: Varsayılan `~/.config/softhsm2/softhsm2.conf`

Standart konumda bir varsayılan SoftHSM konfigürasyonu varsa VE `SOFTHSM2_CONF` ayarlı değilse, `softhsm2-util` onu kullanırdı. İki paralel çağrı varsayılan token deposunda çakışabilirdi. **Burada geçerli değil** — tüm çağrılarımız açık `SOFTHSM2_CONF` geçirir.

### 5.4 YARIŞ DEĞİL: `setup.sh` export'ları

`setup.sh` ve `smoke-test-softhsm.sh` içindeki `export SOFTHSM2_CONF=...` kabuk yereldir. C# `Process.Start` ile çağrıldığında export alt süreçle birlikte sona erer. **Güvenli.**

---

## 6. Önerilen izolasyon noktaları

Bu öneriler 2026-07-31 tarihli denetimin çıktısıdır; güncel blocker ya da eylem listesi değildir (R1'in güncel durumu için bkz. "Güncel durum").

### Fix 1: `IsAvailable()`'ı kaldır veya parametreleştir (DÜŞÜK EFOR)

**Dosya:** `tests/SealForge.Tests/SoftHsmSigningTool.cs`

Seçenek A — Tamamen kaldır:
- Statik `IsAvailable()` yöntemini sil (satır 84-103)
- `SoftHsmSigningToolTests.cs` içindeki `IsAvailable_ReturnsBoolean` testini sil (satır 83-88)
- Gerekçe: hiçbir production kodu bu yönteme kapılanmıyor

Seçenek B — Parametreleştir:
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

### Fix 2: `Pkcs11KeyAccessProviderSessionTests` koleksiyonunu yeniden değerlendir (DÜŞÜK ÖNCELİK)

**Dosya:** `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs`

Bu test sınıfı varsayılan (paralel) koleksiyonda gerçek SoftHSM token'ları oluşturur (`softhsm2-util --init-token` çağırır). Şu an güvenli olsa da (benzersiz dizinler, alt süreç başına env) kavramsal olarak kırılgandır — gelecekteki bir geliştirici izolasyon desenini korumadan SoftHSM başlatma mantığını kopyalarsa yarış üretebilir.

**Seçenek:** Bu sınıfa `[Collection("SoftHsmColl")]` ekle. Maliyet: bu testler diğer SoftHSM testleriyle serileşir; her biri < 1 saniye sürdüğü için ihmal edilebilir. Fayda: net anlamsal gruplama — "SoftHSM'e dokunan her şey tek serileştirilmiş koleksiyonda."

### Fix 3: Deseni belgele (DOCS)

Dosya: `tests/SealForge.Tests/Infrastructure/SoftHsm/README.md`

İzolasyon kontratını açıklayan bir "Pattern" bölümü ekle:
```markdown
## Isolation Contract

- NEVER set SOFTHSM2_CONF process-wide (no `Environment.SetEnvironmentVariable`)
- ALWAYS pass SOFTHSM2_CONF per-subprocess via `ProcessStartInfo.Environment`
- ALWAYS use unique token directories (`Path.GetTempPath() + Guid`)
- ALWAYS call `process.Dispose()` or use `using` to clean up subprocesses
```

---

## 7. Doğrulama kontrol listesi

Bu kontrol listesi, raporun hazırlandığı andaki uygulama denetimi içindi ve tarihseldir; güncel doğrulama adımları [testing.md](testing.md) ve ilgili koşum çıktılarıdır.

- [ ] `SoftHsmSigningTool.IsAvailable()` artık süreç geneli env okumuyor (veya kaldırıldı)
- [ ] Tüm SOFTHSM2_CONF mutasyonları yalnızca alt süreç başına (doğrulandı)
- [ ] Kod tabanında `Environment.SetEnvironmentVariable("SOFTHSM2_CONF", ...)` yok
- [ ] Tüm SoftHSM testleri diğer test koleksiyonlarıyla paralel çalışabiliyor (doğrulandı)
- [ ] CI `test.yml`: `eval "$(bash setup.sh)"` adımı paralel test yürütmesine karışmıyor (doğrulandı — CI job düzeyinde tek iş parçacıklı)
- [ ] `dotnet test` paralelleştirme açıkken geçiyor (varsayılan xUnit davranışı)

---

## 8. Denetim sırasında dokunulan dosyalar

| Dosya | Rol |
|------|------|
| `tests/SealForge.Tests/SoftHsmTokenFixture.cs` | Fixture (kök) — alt süreç başına env |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenFixture.cs` | Fixture (infra) — alt süreç başına env |
| `tests/SealForge.Tests/SoftHsmSigningTool.cs` | SORUN İÇERİR: `IsAvailable()` süreç geneli env okur |
| `tests/SealForge.Tests/SoftHsmSigningE2ETests.cs` | SoftHsmColl üyesi — alt süreç başına env |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/SoftHsmTokenSigningTests.cs` | SoftHsmColl üyesi — alt süreç başına env |
| `tests/SealForge.Tests/Pkcs11KeyAccessProviderSessionTests.cs` | Varsayılan koleksiyon — alt süreç başına env |
| `tests/SealForge.Tests/SoftHsmSigningToolTests.cs` | Varsayılan koleksiyon — `IsAvailable()` çağırır |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | Kabuk betiği — süreç kapsamlı export |
| `tests/ci/smoke-test-softhsm.sh` | Kabuk betiği — süreç kapsamlı export |
| `.github/workflows/test.yml` | CI — job ortamında SOFTHSM2_CONF ayarlar |
| `docs/development.md` | Dokümantasyon referansları |
| `.env.example` | Dokümantasyon referansı |

---

## 9. Sonuç

SoftHSM test altyapısı **iyi izole edilmişti.** Önceki düzeltme (commit `a0d7cdf`) süreç geneli mutasyonları ortadan kaldırmıştı. Tüm alt süreç çağrıları `ProcessStartInfo.Environment` üzerinden açık `SOFTHSM2_CONF` kullanıyordu ve tüm token dizinleri örnek başına benzersizdi.

**Dikkat gerektiren tek madde:** `SoftHsmSigningTool.IsAvailable()` hâlâ süreç geneli ortam değişkenini okuyordu (Bölüm 5.1, Fix 1). Genel `SOFTHSM2_CONF` durumuna kalan tek bağlılık buydu; düzeltme basitti — yöntemi ya kaldırmak ya da parametreleştirmek.

Test toplamları ve atlama durumu bu raporda sabitlenmez; güncel doğrulama ve güncel test kapsamı için [testing.md](testing.md) ve gerçek koşum çıktıları esastır. (R1'in bu dalda dosyanın silinmesiyle kapandığını "Güncel durum" bölümü kaydeder.)
