# Yerel geliştirme ve hata ayıklama

SealForge birlikte çalışan dört bileşenden oluşur:

| Bileşen | Rol | Nasıl debug edilir |
|---|---|---|
| **PostgreSQL 16** | Veritabanı | Docker container (her zaman) |
| **nginx** | nginx TLS sonlandırma | Docker container |
| **sealforge-web** | Blazor Server UI + REST API | VS F5 / `dotnet run` |
| **sealforge-worker-jsign** | Arka plan imzalama worker'ı | Docker container (veya `dotnet run`) |

Worker bir PKCS#11 token'a ihtiyaç duyar — production'da donanım HSM,
geliştirmede SoftHSM. Container mount'ları deployment ayarlarıdır.
Token/modül/slot ve sertifika permission'ları yalnız UI + PostgreSQL'den
yönetilir; ENV override'ı yoktur.

---

## İçindekiler

- [Mimari (debug görünümü)](#mimari-debug-görünümü)
- [Ön koşullar](#ön-koşullar)
  - [Linux](#linux-ubuntu-2404--debian)
- [Hızlı başlangıç](#hızlı-başlangıç)
  - [SoftHSM token'ı kurun](#1-softhsm-tokenı-kurun)
  - [.env yapılandırması](#2-env-yapılandırması)
  - [Docker servislerini başlatın](#3-docker-servislerini-başlatın)
  - [Web uygulamasında debug](#4-web-uygulamasında-debug)
- [Environment değişkenleri referansı](#environment-değişkenleri-referansı)
- [SoftHSM kurulum ayrıntıları](#softhsm-kurulum-ayrıntıları)
- [Testleri çalıştırma](#testleri-çalıştırma)
- [CI](#ci)
- [Sorun giderme](#sorun-giderme)

---

## Mimari (debug görünümü)

```
┌──────────────────────────────────────────────────┐
│  Makineniz (VS Code / dotnet run)                │
│  ┌──────────────────────┐                        │
│  │  sealforge-web       │──► PostgreSQL (Docker) │
│  │  http://localhost:5290  │   localhost:5432     │
│  └──────────────────────┘                        │
│                                                  │
│  Docker container'ları:                          │
│  ┌──────────────────────┐                        │
│  │  worker-jsign        │──► PostgreSQL          │
│  │  + PKCS#11 token     │──► artifacts/ volume   │
│  └──────────────────────┘                        │
│  ┌──────────────────────┐                        │
│  │  nginx              │──► web:8080            │
│  │  https://localhost    │                        │
│  └──────────────────────┘                        │
└──────────────────────────────────────────────────┘
```

Web ve worker aynı PostgreSQL veritabanını paylaşır. Web imzalama işlerini
kuyruğa yazar; worker işleri alır, PKCS#11 token ile imzalar ve sonucu
saklar. İkisi de aynı `jobs` tablosunu okur/yazar — aralarında HTTP iletişimi
yoktur.

---

## Ön koşullar

### Linux (Ubuntu 24.04 / Debian)

```bash
# Docker Engine + Docker Compose
sudo apt-get install docker.io docker-compose-v2

# .NET 10 SDK
# https://dotnet.microsoft.com/download/dotnet/10.0
# Veya Microsoft APT feed'i ile:
#   https://learn.microsoft.com/dotnet/core/install/linux-ubuntu

# SoftHSM (donanım token'sız yerel imzalama için)
sudo apt-get install softhsm2 opensc openssl

# Doğrulayın
dotnet --version        # 10.0.x
softhsm2-util --version
docker compose version
```

---

## Hızlı başlangıç

### 1. SoftHSM token'ı kurun

```bash
# Linux — tam E2E smoke test scriptini çalıştırır
bash tests/ci/smoke-test-softhsm.sh
```

Bu script geçici bir dizinde token oluşturur, RSA 2048 anahtar çifti üretir,
self-signed bir code-signing sertifikası içe alır, Jsign ile test EXE imzalar
ve imzayı osslsigncode ile doğrular. Geçiyorsa SoftHSM çalışıyor demektir.

Oturumlar arasında kalan kalıcı bir token için doğrudan test fixture'ını
kullanın:

```bash
# Setup scriptinin çıktısını source edin — env değişkenlerini basar
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
echo "SOFTHSM2_CONF=$SOFTHSM2_CONF"
echo "TOKEN_LABEL=$TOKEN_LABEL"
echo "TOKEN_PIN=$TOKEN_PIN"
```

> **PIN:** PIN hiçbir zaman düz metin dosyaya yazılmaz. SoftHSM token PIN'ini
> bir kez Admin → Tokens sayfasında girin; tarayıcı PIN'i worker'ın RSA açık
> anahtarıyla şifreler, worker yalnızca şifreli zarfı saklar.

### 2. `.env` yapılandırması

`.env.example` dosyasını kopyalayın:

```bash
cp .env.example .env
```

`.env` yalnızca host'a özel yolları taşır. **`INTERNAL_API_SECRET` otomatik
üretilir** — one-shot `sealforge-secret-init` servisi ilk açılışta onu (ve
SecretProtector anahtarını) `app-secrets` volume'üne yazar; `.env` girdisi
gerekmez. Token modülü/slotu/sertifikası ve timestamp URL, PostgreSQL'deki
runtime configuration kayıtlarıdır (`pkcs11.modules`, `signing.timestamp_url`)
ve Admin arayüzünden yönetilir; environment override'ları kaldırılmıştır.

```env
# ── PostgreSQL (isteğe bağlı — local dev varsayılanları yeterli) ──
# POSTGRES_USER=postgres
# POSTGRES_PASSWORD=postgres

# ── Worker mount'ları ───────────────────────────────────────
PKCS11_DIR=/usr/lib/softhsm     # SoftHSM host dizini → container'da /usr/lib/pkcs11 (ro)
# PKCS11_DIR=./pkcs11           # satıcı modülü dizini
TRUST_DIR=./trust
SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf
```

Anahtarların anlamı:

- `INTERNAL_API_SECRET` — ilk açılışta `sealforge-secret-init` tarafından
  **otomatik üretilir**. Bilinen bir değeri sabitlemek (rotasyon/otomasyon) için
  [deployment rehberine](deployment-docker-compose.md#secretprotector-anahtarı) bakın.
- `PKCS11_DIR` — host'taki modül dizini; worker container'ına `/usr/lib/pkcs11`
  altına **salt okunur (read-only)** mount edilir.
- `SOFTHSM2_CONF` — SoftHSM yapılandırma dosyası. Host tarafı araçlar, smoke
  scriptleri ve test fixture'ları için geçerlidir; Compose bunu worker
  container'ına ayrıca iletmez. Container worker'ıyla SoftHSM kullanacaksanız
  token dizinine/konfigürasyonuna container içinden erişimi ayrıca
  sağlamalısınız (yalnız `PKCS11_DIR` dizini `/usr/lib/pkcs11` altına mount edilir).
- `TRUST_DIR` — yerel sertifika trust store'u (`./trust`, SoftHSM için boş
  olabilir).
- `PIN_FILE` — kaldırıldı; düz metin PIN dosyası akışı ve `secrets/token_pin`
  mount'u silindi. Tek PIN yolu Admin → Tokens'taki tarayıcı-şifreli zarftır.

> **Local dev başlatma:** override dosyası gerekmez — `docker compose up -d`.
> SoftHSM token PIN'ini bir kez Admin → Tokens'ta girin; worker hiçbir zaman
> düz metin PIN dosyası okumaz.

#### Sabit `pkcs11/` kuralı

Satıcı PKCS#11 modüllerini repo içindeki `./pkcs11/` dizininde tutun. Compose
worker mount'u sabittir: host'taki `./pkcs11/` container'da `/usr/lib/pkcs11/`
olur. `.env`'e şu satırı ekleyin:

```env
PKCS11_DIR=./pkcs11
```

Ardından `.so` dosyalarını bu dizine kopyalayın ve container içi yollarını
Admin → Settings → Signing bölümündeki **pkcs11.modules** ayarına yazın
(satır başına bir mutlak Linux `.so` yolu):

```bash
mkdir -p ./pkcs11
cp /path/to/vendor-module.so ./pkcs11/

# Admin → Settings → Signing (pkcs11.modules):
#   /usr/lib/pkcs11/vendor-module.so
#   /usr/lib/pkcs11/another-module.so
```

OpenSC varsayılan modül adayıdır. Tarayıcı, OpenSC ile `pkcs11.modules`
listesindeki modülleri birlikte yükler, token'ları serial/label ile
tekilleştirir ve kaynak kütüphaneyi Admin → Tokens envanterinde tutar. Seçilen
token'ın modül/slot/seri/üretici kimliği `registered_tokens` içinde saklanır;
okunabilir bütün sertifikalar `token_certificates` envanterindedir (varsayılan
sertifika seçilmez). Tek kaynak DB/UI'dır.

Docker'ı başlatmadan önce her kütüphanenin Docker Engine mimarisiyle
eşleştiğini ve yerel bağımlılıklarının çözülebildiğini doğrulayın:

```bash
file ./pkcs11/*.so
ldd ./pkcs11/vendor-module.so
```

x86_64 Docker için x86_64 bir `.so`, ARM64 Docker için aarch64/arm64 bir `.so`
kullanın. Windows `.dll` dosyası Linux worker imajında kullanılamaz. `file`
mimari uyumsuzluklarını, `ldd` ise eksik vendor runtime kütüphanelerini worker
taraması denenmeden önce gösterir.

### 3. Docker servislerini başlatın

```bash
# PostgreSQL + web + worker (dördü birlikte) başlatın
docker compose up -d

# Veya yalnız PostgreSQL + worker (web'i ayrı debug edin)
docker compose up -d postgres sealforge-worker-jsign

# Her şeyin sağlıklı olduğunu kontrol edin
docker compose ps
docker compose logs sealforge-worker-jsign | tail -20
```

Worker temel stack'te varsayılan olarak çalışır (yalnız fiziksel-USB `pcscd`
sidecar'ı profile ile kapılıdır). USB override'ını kullanmıyorsanız
`--profile` bayrağı gerekmez — worker, web ve postgres ile birlikte başlar.

Worker'ın token'ı bulduğunu doğrulayın:

```bash
docker compose logs sealforge-worker-jsign | grep -i "pkcs11\|token\|thumbprint"
```

PKCS#11 modülünün başarıyla yüklendiğine dair satırlar görmelisiniz. Modül
yüklenemediğine dair hatalar görürseniz önce şunları kontrol edin: modül
dosyası host dizininde mi ve `${PKCS11_DIR}` ile `/usr/lib/pkcs11` altına
read-only mount edilmiş mi; container içi mutlak `.so` yolu Admin → Settings →
Signing bölümündeki `pkcs11.modules` kaydında listeli mi; ya da satıcı
kütüphanesinin bağımlılıkları eksik mi (`ldd`). OpenSC imajla birlikte
geldiği için ek ayar gerektirmez.

### 4. Web uygulamasında debug

#### Linux

```bash
# Yerelde çalışan web uygulamasının Docker'daki PostgreSQL'e
# erişebilmesi için connection string'i ayarlayın:
export ConnectionStrings__SealForgeDb="Host=localhost;Database=sealforge;Username=postgres;Password=postgres"

cd src/SealForge.Web
dotnet run
# → http://localhost:5290
# → https://localhost:7291
```

`ConnectionStrings__SealForgeDb` env değişkeni `appsettings.json`'ı geçersiz
kılar. `Program.cs` içindeki varsayılan `Host=localhost;...` şeklindedir;
host'tan çalışan web uygulamasının Docker'daki PostgreSQL'e erişebilmesi için
5432 portunun host'a yayınlanmış olması gerekir. Temel Compose dosyası yalnız
nginx'in 443 portunu yayınlar — PostgreSQL portunu yayınlamaz. Host'tan
`dotnet run` senaryosu için 5432'yi küçük bir yerel override ile açın:

```bash
# docker-compose.dev-local.yml (gitignore'da tutun)
# services:
#   postgres:
#     ports:
#       - "5432:5432"
docker compose -f docker-compose.yml -f docker-compose.dev-local.yml up -d postgres
```

**VS Code ile debug:**

1. Proje kökünü VS Code'da açın
2. C# Dev Kit eklentisini kurun
3. `src/SealForge.Web/Program.cs` dosyasını açın
4. **F5** tuşuna basın (veya Run → Start Debugging)
5. İstendiğinde "C#" ortamını seçin
6. Launch projesi olarak `SealForge.Web` seçin

`launch.json` yoksa `.vscode/launch.json` oluşturun:

```json
{
    "version": "0.2.0",
    "configurations": [
        {
            "name": "SealForge.Web",
            "type": "dotnet",
            "request": "launch",
            "projectPath": "${workspaceFolder}/src/SealForge.Web/SealForge.Web.csproj",
            "env": {
                "ConnectionStrings__SealForgeDb": "Host=localhost;Database=sealforge;Username=postgres;Password=postgres",
                "ASPNETCORE_ENVIRONMENT": "Development"
            }
        }
    ]
}
```

**`dotnet watch` ile CLI debug:**

```bash
cd src/SealForge.Web
dotnet watch run
# Kod değişikliklerinde hot reload — yeniden başlatma gerekmez
```

---

## Environment değişkenleri referansı

Bu bölüm altyapı/bootstrap/deployment değerlerini listeler. **UI üzerinden
yönetilen runtime ayarlarının (token/modül/slot/sertifika seçimi, timestamp
URL, PIN persistence) ENV karşılığı yoktur**; tek kaynak UI + PostgreSQL'dir.
Geri kalan değerler için `.env` kullanılır ve `.env` `gitignore`'dadır —
ayarlarınız yerelde kalır.

Aksi belirtilmedikçe aşağıdaki değişkenler **isteğe bağlıdır** — local dev ve
asgari deployment için varsayılanlar vardır.

---

### A. `.env` — Docker Compose kısa yol değişkenleri

Bunlar `.env` içinde ayarladığınız kısa adlardır. Docker Compose bunları
doğrudan okur ve container'lara karşılık gelen uzun config anahtarları olarak
enjekte eder (§B).

#### Veritabanı

| Değişken | Gerekli | Compose varsayılanı | Açıklama |
|---|---|---|---|
| `POSTGRES_USER` | Hayır | `postgres` | PostgreSQL superuser adı |
| `POSTGRES_PASSWORD` | Hayır | `postgres` | PostgreSQL superuser parolası |

#### İç API (Web ↔ Worker)

| Değişken | Gerekli | Compose varsayılanı | Açıklama |
|---|---|---|---|
| `INTERNAL_API_SECRET` | Hayır (otomatik üretilir) | *(one-shot `sealforge-secret-init` provision eder)* | Web→worker iç API çağrılarını doğrulayan paylaşılan sır. İlk açılışta `app-secrets` volume'üne otomatik üretilir; `AddKeyPerFile` ile okunur. Bilinen bir değeri yalnız rotasyon/otomasyon için sabitleyin (deployment rehberine bakın) |

#### Worker — PKCS#11 / imzalama

Token, slot ve sertifika envanteri `registered_tokens` / `token_certificates`
tablolarında; yetkiler `signing_permissions` tablosundadır. UI runtime
ayarları PostgreSQL'den yönetilir. ENV karşılıkları ve override yolları
yoktur.

| Ayar | Varsayılan | UI | Davranış |
|---|---|---|---|
| `pkcs11.modules` | Boş | Admin → Settings → Signing | OpenSC yanında taranacak mutlak Linux `.so` yolları |
| `signing.timestamp_url` | `https://timestamp.digicert.com` | Admin → Settings → Signing | Zorunlu timestamp authority; boş değer imzalamayı engeller (bypass yok) |
| Token/slot/sertifika envanteri | Kayıt yok | Admin → Tokens | Tam envanter, varsayılan sertifika yok |
| Sertifika kullanma yetkisi | Yetki yok | Admin → Signing Permissions | Principal başına sertifika permission'ı; istek açık `assignmentId` seçer |
| PIN persistence | Kapalı | Admin → Settings → Signing (`token.pin_persist`) | Şifreli PIN zarfının/worker RSA anahtarının yeniden başlatma sonrası kalıcılığı |

| Değişken | Gerekli | Compose varsayılanı | Açıklama |
|---|---|---|---|
| `PIN_FILE` | — (kaldırıldı) | — | **Kaldırıldı** — düz metin PIN dosyası akışı silindi; tek PIN yolu tarayıcı-şifreli zarftır |

#### Worker — host mount dizinleri

| Değişken | Gerekli | Compose varsayılanı | Açıklama |
|---|---|---|---|
| `SECRETS_DIR` | — (kaldırıldı) | — | **Kaldırıldı** — `token_pin` bind mount'u silindi; PIN hiçbir zaman düz metin dosya değildir |
| `PKCS11_DIR` | Hayır | `./pkcs11` | HSM sürücülerini içeren host dizini → `/usr/lib/pkcs11` altına mount edilir |
| `TRUST_DIR` | Hayır | `./trust` | CA sertifikalarını içeren host dizini → `/etc/ssl/certs/sealforge` altına mount edilir |

#### Nginx / TLS

| Değişken | Gerekli | Compose varsayılanı | Açıklama |
|---|---|---|---|
| `SEALFORGE_TLS_MODE` | Hayır | `external` | TLS modu: `external` (kendi sertifikanız) veya `local-self-signed` |
| `SEALFORGE_PUBLIC_URL` | Hayır | `https://sealforge.example.com` | Genel URL (SAN doğrulaması ve üretilen linkler için) |
| `SEALFORGE_TLS_CERT_FILE` | Hayır | `/etc/nginx/certs/fullchain.pem` | TLS sertifika dosyası yolu (container yolu) |
| `SEALFORGE_TLS_KEY_FILE` | Hayır | `/etc/nginx/certs/key.pem` | TLS özel anahtar yolu (container yolu) |
| `SEALFORGE_MAX_UPLOAD_SIZE` | Hayır | `1024` | Maksimum upload boyutu (MiB). Nginx `client_max_body_size = bu değer + 5` hesaplar. Üst sınır: `4096` |

#### Production imaj release sözleşmesi

| Değişken | Gerekli | Varsayılan | Açıklama |
|---|---|---|---|
| `SEALFORGE_IMAGE_VERSION` | Hayır (prod override için zorunlu) | güncel release tag'i | Production override'ın seçtiği imzalı release sürümü |
| `SEALFORGE_WEB_IMAGE_DIGEST` | Production override için evet | — | Korumalı release register'ından web imaj index digest'i |
| `SEALFORGE_WORKER_IMAGE_DIGEST` | Production override için evet | — | Korumalı release register'ından worker imaj index digest'i |
| `SEALFORGE_NGINX_IMAGE_DIGEST` | Production override için evet | — | Korumalı release register'ından nginx imaj index digest'i |

Production override her imajı `tag@sha256:<digest>` biçiminde birleştirir ve
digest eksikken fail-closed davranır. Mevcut register yalnız linux/arm64
destekler; amd64 production manifesti bağımsız olarak yayınlanıp register'a
eklenene kadar lokal x86_64 geliştirmesi için imzalı local-build base Compose
yolunu kullanın.

#### SoftHSM (yerel geliştirme)

| Değişken | Gerekli | Compose varsayılanı | Açıklama |
|---|---|---|---|
| `SOFTHSM2_CONF` | Hayır | — | SoftHSM2 yapılandırma dosyası yolu. Host tarafı testler ve smoke scriptleri kullanır; Compose bunu worker container'ına iletmez (varsayılan olarak compose'da yoktur) |

---

### B. .NET yapılandırma anahtarları (kebab veya `__` çift alt çizgi)

Bunlar .NET kodunun okuduğu uzun config anahtarlarıdır. Docker Compose
bunların çoğunu yukarıdaki `A` kısa yollarından otomatik enjekte eder.

#### Web uygulaması (`SealForge.Web`)

| Yapılandırma anahtarı | .env / env var | Varsayılan | Gerekli | Açıklama |
|---|---|---|---|---|
| `ConnectionStrings:SealForgeDb` / `ConnectionStrings__SealForgeDb` | `ConnectionStrings__SealForgeDb` | `Host=localhost;...` | Evet | PostgreSQL connection string |
| `SEALFORGE_MAX_UPLOAD_SIZE` | `SEALFORGE_MAX_UPLOAD_SIZE` | `1024m` | Hayır | Maksimum istek gövdesi boyutu. Sonek: `m` (MiB) veya `g` (GiB). Geçersiz / üst sınır aşan (`4096m`) değer → container başlangıçta çıkar |
| `HealthChecks:ArtifactStoragePath` / `HealthChecks__ArtifactStoragePath` | — | `<cwd>/artifacts` | Hayır | Health check'ler için artifact depolama yolu |
| `HealthChecks:PgDataPath` / `HealthChecks__PgDataPath` | — | _(yok)_ | Hayır | Disk health check'i için PostgreSQL data dizini; ayarlanmazsa atlanır |
| `HealthChecks:DiskDegradedUsageThreshold` / `HealthChecks__DiskDegradedUsageThreshold` | — | `0.90` | Hayır | Degraded health durumunu tetikleyen disk kullanım oranı |
| `PostgreSqlBackupRestore:PgDumpPath` / `PostgreSqlBackupRestore__PgDumpPath` | — | `pg_dump` | Hayır | pg_dump çalıştırılabilir yolu |
| `PostgreSqlBackupRestore:PgRestorePath` / `PostgreSqlBackupRestore__PgRestorePath` | — | `pg_restore` | Hayır | pg_restore çalıştırılabilir yolu |
| `PostgreSqlBackupRestore:CommandTimeoutSeconds` / `PostgreSqlBackupRestore__CommandTimeoutSeconds` | — | `1800` | Hayır | Backup/restore komut timeout'u (saniye) |
| `PostgreSqlBackupRestore:TemporaryDirectory` / `PostgreSqlBackupRestore__TemporaryDirectory` | — | `<temp>/sealforge-backups` | Hayır | Yedek artifact'ları için geçici dizin |
| `PostgreSqlBackupRestore:MaxRestoreBytes` / `PostgreSqlBackupRestore__MaxRestoreBytes` | — | `4294967296` (4 GiB) | Hayır | Restore için kabul edilen maksimum byte |
| `SecretProtector:KeyFilePath` / `SecretProtector__KeyFilePath` | — | `/run/sealforge-secrets/sealforge_protector_key` | Hayır | Tam olarak 32 byte'lık SecretProtector anahtar dosyası yolu (`sealforge-secret-init` otomatik provision eder) |
| `SecretProtector:FailOnMissingKey` / `SecretProtector__FailOnMissingKey` | — | Development/Testing dışında `true` | Hayır | Anahtar dosyası eksikken başlangıçta fail |
| `SecretProtector:AllowDevelopmentFallback` / `SecretProtector__AllowDevelopmentFallback` | — | Yalnız Development/Testing/IntegrationTest'te `true` | Hayır | Deterministik fallback'e yalnız onaylı non-production ortamlarda açıkça izin verir |

#### Worker (`SealForge.Worker.Jsign`)

| Yapılandırma anahtarı | .env / env var | Varsayılan | Gerekli | Açıklama |
|---|---|---|---|---|
| `ConnectionStrings:SealForgeDb` / `ConnectionStrings__SealForgeDb` | `ConnectionStrings__SealForgeDb` | — (worker'ın fallback'i yok — compose ayarlar) | **Evet** | PostgreSQL connection string |
| `Worker:PinSecretFilePath` / `Worker__PinSecretFilePath` | — (kaldırıldı) | — | Hayır | **Kaldırıldı** — runtime-only lease yolu `JsignSigningTool` tarafından şifreli PIN store'dan üretilir; config'den asla okunmaz |
| `Worker:AllowLegacyPinSecretFallback` / `Worker__AllowLegacyPinSecretFallback` | — (kaldırıldı) | `false` | Hayır | **Kaldırıldı** — düz metin PIN dosyası fallback'i silindi; tek secret-file lease kaynağı şifreli PIN store'dur |
| `Worker:InternalApiSecret` / `Worker__InternalApiSecret` | — (otomatik) | *(one-shot `sealforge-secret-init` üretir)* | Hayır | İç durum/PIN API'sinin paylaşılan sırrı; ortak `app-secrets` volume'üne (`/run/sealforge-secrets`) otomatik üretilir, `AddKeyPerFile` ile okunur. Uyuşmazlıkta worker middleware'i 401 döner |
| `Worker:VerificationTrustStorePath` / `Worker__VerificationTrustStorePath` | — | `/etc/ssl/certs/ca-certificates.crt` | Hayır | Authenticode ve NuGet doğrulamasında kullanılan yeniden oluşturulmuş OS CA bundle'ı |
| `Worker:ArtifactStoragePath` / `Worker__ArtifactStoragePath` | — | `/var/lib/sealforge/artifacts` | Hayır | İmzalı artifact depolama yolu |
| `Worker:SecretsDirectory` / `Worker__SecretsDirectory` | — | `/run/sealforge-secrets` | Hayır | Paylaşılan `app-secrets` volume yolu (iç API sırrı, `AddKeyPerFile` ile okunur) |
| `Worker:StatusApiPort` / `Worker__StatusApiPort` | — | `8081` | Hayır | Bridge ağına açılan iç durum API'si portu (host'a yayınlanmaz) |

#### ASP.NET Core yerleşik

| Yapılandırma anahtarı | .env / env var | Varsayılan | Gerekli | Açıklama |
|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Production` | Hayır | Ortam adı. Ayrıntılı hata sayfaları için `Development` yapın |
| `ASPNETCORE_URLS` | `ASPNETCORE_URLS` | `http://+:8080` (compose) | Hayır | Web host'unun bağlandığı URL |
| `DOTNET_ENVIRONMENT` | `DOTNET_ENVIRONMENT` | — | Hayır | Worker ortam adı (host builder varsayılanı: `Production`) |

---

### C. Nginx entrypoint — iç / türetilmiş değişkenler

Bunlar Nginx container'ının **içinde** başlangıçta hesaplanır veya export
edilir. Bunları `.env`'de siz ayarlamazsınız — yukarıdaki `A` değişkenlerinden
türetilir ya da TLS sertifikasından çıkarılır.

| Değişken | Kaynak | Örnek değer | Açıklama |
|---|---|---|---|
| `SEALFORGE_SERVER_NAME` | `SEALFORGE_PUBLIC_URL`'den türetilir | `sealforge.example.com` | Public URL'den çıkarılan host |
| `SEALFORGE_CLIENT_MAX_BODY_SIZE` | `SEALFORGE_MAX_UPLOAD_SIZE + 5`'ten türetilir | `1029m` | Nginx `client_max_body_size` |
| `SEALFORGE_TLS_FINGERPRINT_SHA256` | Sertifikadan çıkarılır | `a1b2c3...` | DER sertifikasının SHA-256 parmak izi |
| `SEALFORGE_TLS_SUBJECT` | Sertifikadan çıkarılır | `/CN=sealforge.example.com` | Sertifika subject DN'i |
| `SEALFORGE_TLS_ISSUER` | Sertifikadan çıkarılır | `/CN=MyCA` | Sertifika issuer DN'i |
| `SEALFORGE_TLS_NOT_BEFORE` | Sertifikadan çıkarılır | `Jan 1 00:00:00 2026 GMT` | Sertifika geçerlilik başlangıcı |
| `SEALFORGE_TLS_NOT_AFTER` | Sertifikadan çıkarılır | `Jan 1 00:00:00 2027 GMT` | Sertifika geçerlilik bitişi |
| `SEALFORGE_TLS_SAN_MATCHES` | Hesaplanır | `true` / `false` | SAN, `DNS:<PUBLIC_URL_HOST>` içeriyor mu |
| `SEALFORGE_TLS_SELF_SIGNED` | Hesaplanır | `true` / `false` | Issuer subject'e eşit mi (self-signed algılama) |
| `SEALFORGE_TLS_MODE` | Compose'tan geçirilir | `external` | Compose değişkeninin aynası |

Bunlar proxy başlıkları (`X-SealForge-Tls-*`) olarak enjekte edilir ve web
uygulamasındaki `TlsCertificateMetadataService` tarafından health paneli
gösterimi ve sertifika değişimi algılaması için tüketilir.

---

### D. İç runtime değişkenleri (kullanıcı tarafından yapılandırılmaz)

Bunları uygulama çalışma zamanında ayarlar, kullanıcı asla.

| Değişken | Ayarlayan | Açıklama |
|---|---|---|
| `PGPASSWORD` | `PostgreSqlBackupRestoreService` / `InitialSetupRestoreService` | `pg_dump`/`pg_restore` alt süreçleri için PostgreSQL parolası. Süreç argümanlarına asla konmaz |

---

### E. Docker Compose yerleşik değişkeni

| Değişken | Gerekli | Açıklama |
|---|---|---|
| `COMPOSE_PROFILES` | Hayır | Docker Compose profilleri. Yalnız fiziksel-USB `usb` profili kapılıdır — worker varsayılan olarak çalışır. pcscd sidecar'ını etkinleştirmek için `COMPOSE_PROFILES=usb` ayarlayın veya `-f docker-compose.usb.yml` kullanın |

---

### F. Teste özel değerler

SoftHSM test fixture'ı `SOFTHSM2_CONF` ortam değişkenini kullanır
(libsofthsm2 konfigürasyonu `C_Initialize` sırasında okur).
`tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` çıktısı
`SOFTHSM2_CONF`, `TOKEN_LABEL`, `TOKEN_PIN` ve `CERT_ID` değerlerini üretir;
xUnit fixture'ı (`SoftHsmPkcs11TestToken`) kendi izole token dizinini kurar,
`SOFTHSM2_CONF`'u süreç genelinde ayarlar ve dispose sırasında önceki değeri
geri yükler (test koleksiyonu serileştirilir).

Eski `WORKER_PKCS11_MODULE_PATH` / `WORKER_CERT_THUMBPRINT` / `WORKER_TOKEN_PIN`
test değişkenleri **artık yoktur**; worker seçimleri UI + PostgreSQL'den
geldiği için test helper'ları kendi token'ını doğrudan kurar. Bu değerler
yalnız test fixture'ları içindir; runtime signing yapılandırmasına ENV ile
müdahale etmez.

### G. CI/CD yayın sınırı

Docker Hub kimlik bilgileri GitHub Actions'ta saklanmaz ve hiçbir repository
workflow'u tarafından referans edilmez. Tam test workflow'unun push
tetikleyicisi yalnız `main` dalıyla sınırlıdır; tag üzerinde çalışabilen
herhangi bir workflow `secrets.` referansı içermemelidir. Release operatörü
ayrı kontrol edilen bir makinede kimlik doğrular, imajları çevrimdışı yayınlar,
imaj index digest'lerini korumalı release register'ına kaydeder ve bu
digest'leri production ön kontrolüne verir.

## SoftHSM kurulum ayrıntıları

SoftHSM, bir PKCS#11 donanım güvenlik modülünü yazılımda taklit eder.
Geliştirme ve CI'da fiziksel HSM token'ı olmadan kod imzalama hattını test
etmek için kullanılır.

### Genel bakış

Test altyapısında iki giriş noktası vardır:

| Script | Amaç |
|--------|---------|
| `tests/ci/smoke-test-softhsm.sh` | **Tamamen bağımsız** E2E smoke testi — tüm token kurulumunu içerir, bir test .NET EXE/DLL oluşturur, Jsign ile imzalar ve osslsigncode ile doğrular. CI bunu kullanır. |
| `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` | Hafif kurulum — token oluşturur ve source edilecek env değişkenlerini basar. xUnit test fixture'ları kullanır. |

İkisi de **idempotenttir** — birden çok kez çalıştırmak güvenlidir. Token
zaten varsa kurulum atlanır.

### Ön koşullar

```bash
# Ubuntu / Debian
sudo apt-get install softhsm2 opensc openssl osslsigncode

# Doğrulayın
softhsm2-util --version
pkcs11-tool --version
openssl version
```

İmzalama için: [Jsign JAR](https://github.com/ebourg/jsign/releases) at `/opt/jsign.jar`
(veya test wrapper'ında `JSIGN_JAR` env değişkenini ayarlayın).

**Java 11+** Jsign için gereklidir.

### Hızlı başlangıç (bağımsız smoke test)

```bash
# Repo kökünden — tam imzala+doğrula hattını test eder
bash tests/ci/smoke-test-softhsm.sh
```

### Adım adım manuel kurulum (Linux)

Bu adımlar mevcut shell'den sonra da kalan kalıcı bir SoftHSM token'ı
oluşturur.

```bash
# ── 1. Dizinleri ayarlayın ──
export TOKEN_DIR=/tmp/sealforge-softhsm-tokens
export TOKEN_LABEL="SealForgeTest"
export TOKEN_PIN="12345678"
export CERT_ID="A1B2"
export CERT_SUBJECT="/CN=SealForge Test Signing/O=SealForge Test/OU=Development"

mkdir -p "$TOKEN_DIR"

# ── 2. SoftHSM yapılandırmasını oluşturun ──
# Bu, SoftHSM'e token verisini diskte nerede saklayacağını söyler
cat > "$TOKEN_DIR/softhsm2.conf" <<EOF
directories.tokendir = $TOKEN_DIR
objectstore.backend = file
log.level = ERROR
EOF
export SOFTHSM2_CONF="$TOKEN_DIR/softhsm2.conf"

# ── 3. Bir SoftHSM slot'u (token) başlatın ──
# --free     ilk uygun slot'u kullan
# --label    token için dostane ad
# --so-pin   Security Officer PIN'i (token yönetimi için)
# --pin      User PIN'i (imzalama işlemleri için)
softhsm2-util --init-token --free --label "$TOKEN_LABEL" \
    --so-pin "$TOKEN_PIN" --pin "$TOKEN_PIN"

# ── 4. RSA 2048-bit özel anahtar üretin ──
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 \
    -out "$TOKEN_DIR/test-key.pem"

# ── 5. Self-signed X.509 sertifikası oluşturun (10 yıl) ──
openssl req -new -x509 -key "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-cert.pem" -days 3650 \
    -subj "$CERT_SUBJECT"

# ── 6. Anahtarı PKCS#8 biçimine çevirin ──
# softhsm2-util --import PKCS#8 DER/PEM ister, eski PKCS#1 değil
openssl pkcs8 -topk8 -nocrypt -in "$TOKEN_DIR/test-key.pem" \
    -out "$TOKEN_DIR/test-key-pkcs8.pem"

# ── 7. Özel anahtarı SoftHSM token'ına içe alın ──
softhsm2-util --import "$TOKEN_DIR/test-key-pkcs8.pem" \
    --token "$TOKEN_LABEL" --label "sealforge-test-key" \
    --id "$CERT_ID" --pin "$TOKEN_PIN"

# ── 8. Sertifikayı SoftHSM token'ına içe alın ──
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --write-object "$TOKEN_DIR/test-cert.pem" \
    --type cert --label "sealforge-test-cert" --id "$CERT_ID"

# ── 9. Token'daki nesneleri doğrulayın ──
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login \
    --pin "$TOKEN_PIN" --list-objects

# Beklenen çıktı:
#   Public Key Object; RSA 2048 bits
#   label:      sealforge-test-key
#   ID:         a1b2
#   Certificate Object; type = X.509 cert
#   label:      sealforge-test-cert
#   ID:         a1b2

# ── 10. Sertifikanın SHA-1 parmak izini alın (referans) ──
# Admin → Tokens envanterini doğrulamak için kullanılır; .env'e yazılmaz
# (environment override yoktur).
openssl x509 -in "$TOKEN_DIR/test-cert.pem" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
# Örnek çıktı: 85AADC6657F7BE59F4462174EF50AAB4A4AE3F54

# ── 11. PIN ──
# PIN dosyası yoktur. PIN bir kez Admin → Tokens'ta girilir; tarayıcı
# WebCrypto ile şifreler, worker yalnızca şifreli zarfı ve kısa ömürlü
# /dev/shm lease'ini kullanır.

# ── 12. Anahtar malzemesini temizleyin ──
# Anahtar ve sertifika artık token'da — geçici dosyalar gerekmiyor
rm -f "$TOKEN_DIR/test-key.pem" "$TOKEN_DIR/test-key-pkcs8.pem"
```

### Geliştirme için kalıcı token

Oturumlar arasında kalan bir token için (`mktemp` tabanlı smoke testlerden
farklı olarak):

```bash
# setup.sh'ı doğrudan kullanın — idempotenttir
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
echo "SOFTHSM2_CONF=$SOFTHSM2_CONF"
echo "TOKEN_LABEL=$TOKEN_LABEL"
echo "TOKEN_PIN=$TOKEN_PIN"
```

### Anahtar ve sertifika ayrıntıları

| Özellik | Değer |
|----------|-------|
| Token label | `SealForgeTest` |
| SO PIN | `12345678` (dev'de user PIN ile aynı) |
| User PIN | `12345678` |
| Anahtar label | `sealforge-test-key` |
| Anahtar tipi | RSA 2048-bit |
| Anahtar ID | `A1B2` (bazı araçlarda küçük harf hex) |
| Sertifika label | `sealforge-test-cert` |
| Sertifika tipi | Self-signed X.509 v3 |
| Sertifika geçerliliği | 10 yıl (3650 gün) |
| Subject | `/CN=SealForge Test Signing/O=SealForge Test/OU=Development` |

### SoftHSM ile Jsign imzalama

Token başlatıldıktan sonra:

```bash
# Jsign için bir PKCS#11 config dosyası oluşturun
cat > pkcs11.cfg <<EOF
name = SoftHSM
library = /usr/lib/softhsm/libsofthsm2.so
slot = 0
EOF

# Bir dosyayı imzalayın
java -jar /opt/jsign.jar \
    --keystore pkcs11.cfg \
    --storetype PKCS11 \
    --alias sealforge-test-cert \
    --storepass file:softhsm-pin.txt \
    --tsaurl "http://timestamp.digicert.com" \
    myfile.exe

# Doğrulayın
osslsigncode verify -CAfile my-cert.pem myfile.exe
```

---

## Testleri çalıştırma

```bash
# Tüm testler (repo kökünden)
dotnet test

# Belirli test projesi
dotnet test tests/SealForge.Tests

# Filtreyle
dotnet test --filter "FullyQualifiedName~SigningService"

# Hata ayıklama için ayrıntılı çıktı
dotnet test -v detailed
```

Testler PostgreSQL için **Testcontainers** kullanır — veritabanı için Docker
Compose gerekmez. Testcontainers her test çalıştırmasında taze bir
`postgres:16-alpine` container'ı başlatır.

SoftHSM tabanlı entegrasyon testleri host'ta `softhsm2` kurulu olmasını
gerektirir. `tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh` fixture'ı
ve `SoftHsmPkcs11TestToken` helper'ı test sınıfı başına izole token kurar.

---

## CI

CI hattı (`.github/workflows/test.yml`) SoftHSM'i kurar ve token'ı doğrudan
GitHub Actions runner'ında yapılandırır:

```bash
sudo apt-get install -y softhsm2 opensc openssl osslsigncode
chmod +x tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh
eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh)"
dotnet test
```

Docker Compose **kullanmaz** — testler Testcontainers ile kendi kendine
yeterlidir.

Smoke test (`tests/ci/smoke-test-softhsm.sh`) da CI'da ayrı bir gate olarak
tam sign+verify hattını doğrulamak üzere çalıştırılır.

> Bu doküman generic CI mimarisini anlatır. Bu çalışmanın commit'leri
> `[skip ci]` taşır; burada hiçbir çalıştırma için "CI geçti" iddiası yapılmaz.

---

## Sorun giderme

### "PKCS#11 module: cannot open shared object file" (worker)

Worker, yapılandırılmış modülü container içinde açamıyor. Sırasıyla kontrol
edin:

1. Satıcı modülü host'ta `./pkcs11/` (veya `${PKCS11_DIR}`) altında mı ve
   worker'a `/usr/lib/pkcs11` olarak read-only mount edilmiş mi?
2. Modül yolu Admin → Settings → Signing bölümündeki `pkcs11.modules`
   kaydında container içi mutlak `.so` yolu olarak listeli mi?
3. OpenSC varsayılanı worker imajında gelir; imaj içi modül için ek ayar
   gerekmez.
4. Kütüphane mimarisi Docker Engine mimarisiyle eşleşiyor mu ve yerel
   bağımlılıkları çözülüyor mu (`file`, `ldd`)?

Ardından `docker compose down && docker compose up -d` ile yeniden başlatın.
Modül/slot/sertifika için `.env` override'ı yoktur.

### "No slot with a token was found" (SoftHSM)

SoftHSM config bulunamadı. Host tarafında (worker `dotnet run` ile
çalışıyorsa) `SOFTHSM2_CONF` ayarlı olmalıdır. Kontrol:

```bash
# Token dizini var mı?
ls /tmp/sealforge-softhsm-tokens/

# SOFTHSM2_CONF ayarlı mı?
echo $SOFTHSM2_CONF

# Slot'ları elle listeleyin
softhsm2-util --show-slots
```

SoftHSM'i Docker dışında çalıştırıyorsanız ayarlayın:

```bash
export SOFTHSM2_CONF=/tmp/sealforge-softhsm-tokens/softhsm2.conf
```

Container worker'ıyla SoftHSM kullanıyorsanız unutmayın: Compose yalnız
`PKCS11_DIR` dizinini `/usr/lib/pkcs11` altına mount eder ve `SOFTHSM2_CONF`'u
container'a iletmez; token dizinine erişimi/konfigürasyonu ayrıca sağlamanız
gerekir.

### Web uygulaması PostgreSQL'e bağlanırken "Connection refused"

Web uygulaması varsayılan olarak `Host=localhost;Database=sealforge;...`
kullanır. Host'tan çalışan web için 5432'nin yayınlanmış olması gerekir —
temel Compose bunu yapmaz. Kontrol:

```bash
# PostgreSQL çalışıyor mu?
docker compose ps postgres

# 5432 host'a yayınlanmış mı? (temel compose'da hayır)
docker compose port postgres 5432

# Değilse yerel bir override ile yayınlayın:
#   services:
#     postgres:
#       ports:
#         - "5432:5432"
```

### "Npgsql.PostgresException: 28P01: password authentication failed"

Hatalı DB kimlik bilgisi. `.env`'i kontrol edin veya açıkça ayarlayın:

```bash
export ConnectionStrings__SealForgeDb="Host=localhost;Database=sealforge;Username=postgres;Password=postgres"
```

### Worker başlıyor ama işleri almıyor

Worker loglarına bakın:

```bash
docker compose logs sealforge-worker-jsign --tail 50
```

Sık görülen nedenler:

- **Sertifika/anahtar uyuşmazlığı** — worker token'ı bulur ama yetkili
  sertifikayı bağlayamaz. Nesneleri `pkcs11-tool --list-objects` ile doğrulayın
  ve Admin → Tokens envanterini yenileyin.
- **PIN zarfı okunamıyor** — şifreli PIN zarfı eksik veya bayat. PIN'i
  Admin → Tokens'ta yeniden girin; düz metin PIN dosyası akışı (ve
  `SECRETS_DIR` mount'u) kaldırılmıştır.
- **Timestamp URL erişilemiyor** — Admin → Settings → `signing.timestamp_url`
  kaydını güncelleyin. **Boş bırakmayın:** blank/boş timestamp URL imzalamayı
  engeller (fail-closed); timestamp'i atlayan veya devre dışı bırakan bir yol
  yoktur.
- **Kuyruktaki iş reddedildi** — permission revoke/disable olmuş, token
  emekliye ayrılmış veya principal pasifleşmiş olabilir; `SIGNING_PERMISSION_DENIED`
  ErrorCode'unu Admin Jobs'tan kontrol edin.

### "No certificate matches the authorized signing key"

Worker token'ı buldu, ancak yetkili sertifika token'daki hiçbir anahtarla
eşleşmiyor. Token envanterini, signing principal'a atanmış sertifikayla
karşılaştırın:

```bash
# Token'dan sertifikayı dışa aktar
CERT_DER=$(mktemp)
pkcs11-tool --module /usr/lib/softhsm/libsofthsm2.so --login --pin 12345678 \
    --read-object --type cert --label "sealforge-test-cert" --output-file "$CERT_DER"

# SHA-1 parmak izi (iki nokta yok, büyük harf)
openssl x509 -inform DER -in "$CERT_DER" -noout -fingerprint -sha1 | \
    cut -d= -f2 | tr -d ':'
```

Parmak izi Admin → Tokens envanteriyle eşleşmiyorsa token'ı yeniden
tarayın/kaydedin; sertifika seçimi ve yetkiler Admin arayüzünden yönetilir,
`.env`'e yazılmaz.
