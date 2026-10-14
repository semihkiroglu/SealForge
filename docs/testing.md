# SealForge test doğrulaması

## Tam doğrulama

Tam test paketi; PostgreSQL kalıcılığı, migration, API, yetkilendirme ve audit
senaryolarını birlikte çalıştırır. Sürüm kabulü için bu pakete ek olarak
container/dağıtım kontratları ve source manifest kontrolü gerekir. Yazılım
fixture'ları fiziksel token'ın çalıştığını kanıtlamaz; donanım doğrulaması ayrı
[fiziksel uçtan uca prosedürle](physical-token-smoke-test.md) yapılır.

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
# Gerçekten container kullanmayan belirli bir sınıfı çalıştırın:
dotnet test tests/SealForge.Tests/SealForge.Tests.csproj --no-build --filter 'FullyQualifiedName~SigningPermissionDomainTests'
```

`RequiresDocker` kategorisi tanımlı değildir; bu kategoriyi dışlamak Docker
isteyen testleri ayırmaz. Alt kümeyi gerçek sınıf adıyla açıkça seçin.

> Yalnız birim çalıştırmaları desteklenir; ancak PostgreSQL davranışını,
> migration uyumluluğunu, audit/access event kalıcılığını veya entegrasyon
> testi API akışlarını kapsamaz. Tam doğrulama Docker gerektirir.

## Veritabanı fixture'ları

| Fixture | Arka uç | Docker gerekir | Kapsam |
|---------|---------|----------------|--------|
| PostgreSQL Testcontainers | postgres:16-alpine | Evet | PostgreSQL kalıcılık testleri ve API entegrasyon testleri |
| EF Core InMemory | Bellek içi | Hayır | Domain/birim testleri |

İlişkisel kalıcılık, migration ve veritabanı kısıtları PostgreSQL ile
sınanır. Bellek içi testler bu davranışları veya PostgreSQL transaction
semantiğini doğrulama yerine geçmez.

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

## Uyarı politikası

Hedef **sıfır uyarıdır**; temiz build `0 Warning(s)` raporlamalıdır. Önceki
koşumların uyarı listesi güncel doğrulama kanıtı değildir. NuGet kaynağına
ulaşılamadığı için oluşan `NU1900`, paket güvenlik taramasının tamamlanmadığını
gösterir: kaynağı düzeltip restore/build'i tekrar çalıştırın; uyarıyı bastırmak
veya güvenlik taramasını kapatmak çözüm değildir.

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

CI sonucu yalnız ilgili commit SHA'sının gerçek çalıştırmasından okunur.
`[skip ci]` taşıyan ya da tetikleyici kapsamı dışında kalan bir commit için
çalıştırma yoksa sonuç PASS değildir. Yerel test sonucu ve uzak CI sonucu
ayrı raporlanır.

İmaj yayın bildirim workflow'u bir release gate değildir ve Docker Hub
secret'ları almaz.
