# SealForge test doğrulaması

## Tam doğrulama

Tam doğrulama; veritabanı, entegrasyon, API ve audit davranışının tamamını gerçek
bir PostgreSQL veritabanına karşı doğrular. **Tek release-derecesinde doğrulama
budur.**

```bash
# Ön koşul: Docker (PostgreSQL Testcontainers için)
dotnet restore
dotnet build
dotnet test
```

**Tam doğrulama için Docker zorunludur.** PostgreSQL Testcontainers, test
koleksiyonu başına bir `postgres:16-alpine` container'ı başlatır.

Docker yokken PostgreSQL'e dayanan testler başarısız olur. Bu bilinçlidir —
Docker'sız bir "tam doğrulama" GEÇERSİZ sayılır ve sessizce başarı olarak kabul
edilmez.

## Docker kullanılabilirliği politikası

| Docker | Anlamı |
|---------|---------|
| Var | Tam doğrulama çalıştırılabilir; PostgreSQL'e dayanan testler dahil bütün suite geçmelidir. |
| Yok | Tam doğrulama DOĞRULANMADI. Geliştirici yalnız birim alt kümelerini çalıştırabilir; bu release-derecesinde değildir. |

Lokal tam doğrulama için CI gerekmez — lokal Docker yeterlidir. Testcontainers
lokal Docker daemon'ını kullanır; lokal geliştirmede uzak runner gerekmez.

## Yalnız birim çalıştırmaları

Geliştiriciler hızlı iterasyon için Docker'sız açık test alt kümelerini
çalıştırabilir. Bu çalıştırmalar yalnız kolaylık kısayoludur — **release
doğrulaması değildir**.

```bash
# Container'a dayanan testleri atla (trait/category gerektirir — henüz uygulanmadı)
dotnet test --filter "Category!=RequiresDocker"
```

> Yalnız birim çalıştırmaları desteklenir; ancak PostgreSQL davranışını,
> migration uyumluluğunu, audit/access event kalıcılığını veya entegrasyon
> testi API akışlarını kapsamaz. Tam doğrulama Docker gerektirir.

## Veritabanı fixture'ları

| Fixture | Arka uç | Docker gerekir | Kapsam |
|---------|---------|----------------|--------|
| PostgreSQL Testcontainers | postgres:16-alpine | Evet | PostgreSQL kalıcılık testleri ve API entegrasyon testleri |
| EF Core InMemory | Bellek içi | Hayır | Domain/birim testleri |

**SQLite artık test fixture'ı olarak kullanılmaz.** `bridge2/021` ile
kaldırılmıştır. Bütün DB davranış testleri (audit kalıcılığı, signing job
durumu, API key kalıcılığı, artifact retention, password reset kodları, access
event'leri) PostgreSQL'e karşı çalışır.

## Test projesi yapısı

```
tests/SealForge.Tests/
├── ApiIntegrationTests.cs          # REST API entegrasyonu (PostgreSQL gerekir)
├── PostgreSqlPersistenceTests.cs   # Entity kalıcılığı (PostgreSQL gerekir)
├── PostgreSqlFixture.cs            # Paylaşılan container fixture'ı
├── SecurityAuthTests.cs            # Auth/MFA/audit testleri
├── AsyncJobApiAndOrchestrationTests.cs  # Job kuyruğu/retention testleri
├── HealthEndpointIntegrationTests.cs    # GET /health (stub bağımlılıklar)
├── AdminManagementTests.cs             # Kullanıcı/signing domain + auth
├── AdminRateLimitEndpointsTests.cs     # Admin rate-limit uçları
├── InitialSetupRestoreEndpointTests.cs # Setup restore ucu
├── DeploymentAndDocsTests.cs           # Compose, CI ve doküman bütünlüğü
├── WorkerRegistrationAndJsignSafeguardsTests.cs  # Worker güvenlik kontrolleri
└── ...
```

Test sayıları ve toplam süre bu dokümanda sabitlenmez; güncel sonuçlar her
doğrulama çalıştırmasının kendi çıktısından ve teslim raporundan okunur.

## Beklenen uyarılar

Temel çizgi hedefi **sıfır uyarıdır** — temiz bir build `0 Warning(s)`
raporlamalıdır. Yeni uyarı eklemek doğrulamayı kirletir ve giderilmelidir.

| Uyarı | Durum | Çözüm |
|---------|--------|-----------|
| NU1903 (SQLitePCLRaw 2.1.11) | bridge2/021 ile kaldırıldı | SQLite paketi kaldırıldı |
| CS0105 (yinelenen using) | Düzeltildi | Yinelenen `using` kaldırıldı |
| CS8794 (always-match pattern) | Düzeltildi | Pattern `SoftHsmSigningToolTests` içinde düzeltildi |

## Üretilen çıktı dizinleri

`graphify-out/` ve `src/graphify-out/`, üretilen kod-analizi çıktı
dizinleridir. `.graphifyignore` ile doğrulama dışında tutulur; test veya CI
hatlarında alarm nedeni sayılmaz.

## Docker Hub imaj yayını

Docker Hub yayını bilinçli olarak **çevrimdışı ve operatör kontrollüdür**.
`.github/workflows/docker-hub-publish.yml` yalnız secret'sız bir bildirim
workflow'udur: tag tetikleyicisi, dispatch girdisi, registry login'i ve
imaj build/push adımı yoktur. Tam test workflow'u push olaylarını yalnız
`main` dalında kabul eder; bu nedenle tag push'ları bu workflow ref'ini
seçemez. Böylece tag ile kontrol edilebilen bir workflow ref'i ya da shell
girdisi registry kimlik bilgilerine ulaşamaz.

Operatör, imajları lokal doğrulamadan sonra ayrı kontrol edilen bir makinede
build edip push eder, tam imaj index digest'lerini ve platform kümesini
korumalı release register'ına kaydeder ve production Compose öncesi
`deploy/scripts/verify-production-images.sh` çalıştırır. Mevcut register
yalnızca linux/arm64 destekler. GitHub Actions faturalandırma veya kota durumu
lokal doğrulama kanıtı sayılmaz; operatör servisi eski durumuna getirene kadar
uzak çalıştırma hataları dürüstçe raporlanır.

## CI durumu

Tam test doğrulaması `.github/workflows/test.yml` üzerinden çalışır:

- **Ad:** `Test (full Docker-backed validation)` — branch protection
  kurallarında zorunlu status check olarak bunu kullanın.
- **Tetikleyiciler:** `push` yalnız `main` dalında, `pull_request` ve
  `workflow_call`.

Bu doküman generic CI mimarisini anlatır. Bu çalışmanın commit'leri `[skip ci]`
taşır ve burada hiçbir çalıştırma için "CI geçti" iddiası yapılmaz; sonuçlar
yalnız gerçekten çalıştırılan yerel doğrulamadan raporlanır.

İmaj yayın bildirim workflow'u bir release gate değildir ve Docker Hub
secret'ları almaz.
