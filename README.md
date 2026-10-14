# SealForge — Self-Hosted Kod İmzalama Altyapısı

**SealForge**, PKCS#11 çevresinde kurulmuş açık kaynak, self-hosted bir kod
imzalama platformudur. Operatörün sağladığı kriptografik aygıt ve modüllerle
yazılım artifact'larını imzalamak için merkezi, kontrollü ve audit'lenebilir
bir iş akışı sunar.

SealForge vendor-bağımsız PKCS#11 provider'larla çalışır: USB güvenlik
token'ları, akıllı kartlar, donanım güvenlik modülleri (HSM) ve yazılım tabanlı
PKCS#11 uygulamaları. Özel anahtarlar yapılandırılmış token veya provider
içinde kalır; SealForge erişim kontrolünü, imzalama isteklerini, yürütmeyi,
timestamp'lamayı, doğrulamayı ve audit kayıtlarını yönetir.

## Özellikler

* **PKCS#11 tabanlı imzalama** — USB güvenlik token'ları, akıllı kartlar,
  HSM'ler veya yazılım tabanlı PKCS#11 provider'ları kullanın; özel anahtar
  malzemesi açığa çıkmaz.
* **Merkezi yetkilendirme** — hangi kullanıcı ve API Client'ın hangi kayıtlı
  sertifikayı kullanabileceğini **Signing Permissions** ile kontrol edin.
* **REST API** — imzalama işi gönderin, durumunu izleyin ve doğrulanmış
  imzalı artifact'ı indirin.
* **Yönetim arayüzü** — kullanıcıları, API client'ları, signing
  permission'ları, kimlik doğrulama politikalarını, token sağlığını, işleri ve
  audit kayıtlarını yönetin.
* **İzole imzalama worker'ı** — imzalama ve imza doğrulamasını ayrı bir worker
  sürecinde Jsign üzerinden yürütün.
* **Timestamp ve doğrulama** — imzalı artifact'ları timestamp'layın ve
  indirmeye sunmadan önce imzaları doğrulayın.
* **Audit'lenebilir işlemler** — imzalama etkinliğini ve güvenlikle ilgili
  yönetim işlemlerini izlenebilirlik için kaydedin.
* **Docker Compose deployment** — reverse proxy, web uygulaması, imzalama
  worker'ı ve PostgreSQL veritabanını kendi kendine yeten bir deployment
  olarak çalıştırın.

## Nasıl çalışır

1. Bir kullanıcı veya API Client imzalanacak artifact'ı gönderir.
2. SealForge kimlik doğrulamayı, yetkiyi ve açıkça seçilen signing
   permission'ı değerlendirir.
3. İmzalama worker'ı işlemi yapılandırılmış PKCS#11 provider üzerinden
   gerçekleştirir.
4. İmzalı artifact timestamp'lanır ve imzası doğrulanır.
5. Doğrulanmış artifact indirmeye sunulur.
6. İlgili etkinlik audit izine kaydedilir.

```text
Kullanıcı / CI / API Client
          │
          ▼
      SealForge
 Kimlik doğrulama · Yetki · Audit
          │
          ▼
    Signing Worker
          │
          ▼
 PKCS#11 Token / HSM
          │
          ▼
 Timestamp · Doğrulama · İndirme
```

## Deployment

SealForge, kontrol ettiğiniz altyapıda çalışacak şekilde tasarlanmıştır.
Standart bir deployment şunlardan oluşur:

* Reverse proxy
* SealForge web uygulaması ve REST API
* Ayrı imzalama worker'ı
* PostgreSQL veritabanı
* Operatörün sağladığı PKCS#11 aygıtı veya modülü

İmzalama aygıtı ve özel anahtarları operatörün kontrolünde kalır. SealForge,
yapılandırılmış PKCS#11 provider dışında imzalama özel anahtarı üretmez,
dışa aktarmaz veya saklamaz.

> **Platform desteği:** SealForge **Linux Docker Engine** üzerinde çalışır
> (x86_64 veya arm64 host — worker imajı ve operatörün sağladığı PKCS#11
> modülü host mimarisiyle eşleşmelidir). Fiziksel USB token hotplug, systemd
> ve udev bulunan bir Linux host gerektirir. Bkz.
> [Docker Compose Deployment](docs/deployment-docker-compose.md).

---

## Hızlı başlangıç

SealForge imzalı-release deployment modeli kullanır. Installer, release
asset'lerini GitHub Releases'ten çözer (public release'ler için token
gerekmez; `GITHUB_TOKEN` yalnız private fork/aynalar için ayarlanır),
tarball'ı indirmeden önce `install-manifest.sha256`'nın minisign imzasını,
sonra tarball'ı ve manifest'teki her regular dosyayı doğrular. Doğrulanmış
bundle root sahipli, grup-yazılamaz bir yola terfi ettirilir: varsayılan
olarak `/opt/sealforge/releases/<tarball-sha256>`. Release modunda geçerli
çalışma dizinindeki hiçbir dosyaya güvenilmez.

### Doğrulanmış installer

```bash
# Installer'ı indirip çalıştırın (tek komut, token gerekmez).
curl -fsSL https://github.com/semihkiroglu/SealForge/releases/latest/download/install.sh | bash

# Etkileşimsiz (CI/otomasyon; USB desteği varsayılan kapalı):
curl -fsSL https://github.com/semihkiroglu/SealForge/releases/latest/download/install.sh | bash -s -- --yes

# Local checkout modu (yalnız geliştirme): temiz ağaç, beklenen origin ve
# tam commit zorunludur.
COMMIT_SHA="$(git -C /path/to/cloned/repo rev-parse HEAD)"
bash ./install.sh --local /path/to/cloned/repo --expected-commit "$COMMIT_SHA"
```

Installer şunları yapar:

- GitHub Release asset'lerini resmî release URL'leri üzerinden indirir (raw
  `raw.githubusercontent.com` fallback'i yok; public release'ler token istemez)
- Tarball indirmeden önce manifest'in minisign doğrulamasını yapar
- Tarball ve tüm regular dosya kümesi için SHA-256 doğrulaması yapar
- Tar çıkarmadan önce yol/link/aygıt girdilerini reddeder
- Root sahipli, değiştirilemez release girdileriyle `/opt/sealforge/releases/<sha256>` içine terfi ettirir
- Ön kontroller (Docker, Linux, mimari, Compose)
- `.env.example` → `.env` serileştirmesi ve etkin Compose doğrulaması
- Etkileşimli USB hotplug zinciri kurulumu (udev + systemd + helper)
- Docker Compose başlatması (`--project-directory` + sabitlenmiş proje adı)
- Root sahipli `/etc/sealforge/install-state` metadata'sı (mode 0644; sır yok)
- Sağlık doğrulaması (fail-closed; atlamak için `--allow-unhealthy`)

Installer hiçbir PIN, parola veya GitHub token'ı toplamaz ve diske yazmaz.
`INTERNAL_API_SECRET` ile SecretProtector anahtarı, ilk açılışta one-shot
`sealforge-secret-init` servisi tarafından otomatik provision edilir.

### Kaldırma

Uninstaller, root sahipli durum dosyasını okur ve yalnızca onun doğrulanmış,
SHA-pinli release kökünü kullanır. Geçerli çalışma dizinine güvenmez ve
değiştirilmiş bir hotplug installer'ı çalıştırmaz.

```bash
curl -fsSL https://github.com/semihkiroglu/SealForge/releases/latest/download/uninstall.sh | bash

# Varsayılan olarak root sahipli deployment .env yedeği release kökü dışında
# /etc/sealforge/env-backups/<artifact-sha256>.env.bak altında tutulur.
# Bu yedeği yalnızca artık gerekmediğinde açıkça silin:
bash ./uninstall.sh --remove-env-bak

# Tüm veri volume'lerini kaldır (yıkıcı; --yes yoksa onay ister):
bash ./uninstall.sh --remove-all-data
```

### Manuel (adım adım)

> **Sıfır manuel sır:** `INTERNAL_API_SECRET` (Web→worker iç API'si) ve
> SecretProtector anahtarı, ilk açılışta one-shot `sealforge-secret-init`
> servisi tarafından **otomatik provision edilir**. `openssl` yok, `mkdir`
> yok, `chmod` yok — sadece `install -m 600 .env.example .env` ve `up`.

```bash
# 1. Ortamı hazırlayın
install -m 600 .env.example .env
# 2. .env yalnızca host'a özel yollar için düzenlenir:
#    PKCS11_DIR=./pkcs11        (satıcı modülü kullanılacaksa; read-only mount)
# Token modül listesi, slot/sertifika seçimi, timestamp URL ve PIN Admin
# arayüzünden yönetilir (Admin → Settings → Signing ve Admin → Tokens).
# PKCS#11 modül/slot/sertifika ve timestamp environment override'ları kaldırıldı.

# 3. SoftHSM local dev (donanım token'sız):
#    a) Host'a kurun: sudo apt-get install softhsm2 opensc
#    b) Kalıcı bir test token'ı oluşturun (idempotent):
#       eval "$(bash tests/SealForge.Tests/Infrastructure/SoftHsm/setup.sh /tmp/sealforge-softhsm-tokens)"
#       # PIN dosyaya yazılmaz — bir kez Admin → Tokens'ta girin
#    c) SoftHSM modül yolunu Admin → Settings → Signing (pkcs11.modules)
#       ayarına ekleyin, örn. /usr/lib/pkcs11/libsofthsm2.so
docker compose -f docker-compose.yml up -d --build

# 4. Doğrulayın
docker compose ps
curl -k https://localhost/health

# 5. İlk kurulum: initial setup kodunu web loglarına bir kez basılır:
docker logs sealforge-web 2>&1 | grep "setup code"
```

> **Not:** PIN hiçbir zaman düz metin dosya olarak saklanmaz. Yönetici PIN'i
> Admin → Tokens sayfasında bir kez girer; WebCrypto, PIN'i herhangi bir
> sunucu isteğinden önce worker'ın RSA açık anahtarıyla şifreler. Worker,
> Jsign/PKCS#11 için `/dev/shm` altında kısa ömürlü, yalnız owner erişimli bir
> lease oluşturur ve kullanım sonrası siler.

---

## Donanım token ile imzalama

Donanım token ile imzalama, SealForge'un birincil production yoludur.
Fiziksel USB token'da `docker-compose.usb.yml` kullanılır; root olmayan
imzalama worker'ı hiçbir zaman ayrıcalıklı değildir ve aygıt mount'u almaz.
Ağdan izole, ayrı bir `sealforge-pcscd` sidecar'ı USB character device'larını
(Linux major 189) alır ve worker'a yalnızca Unix socket'ini sunar.

```bash
# Linux
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build

# Token algılama ve hardening smoke testi (PIN istemez)
bash tests/ci/smoke-test-usb-token.sh
```

Çalışan bir deployment'a karşı, gerçek permission-yetkili API → Worker
zincirini uçtan uca test eden (imzalama, zorunlu timestamp ve bağımsız
`osslsigncode` doğrulaması) owner tarafından çalıştırılan test için
`tests/ci/smoke-test-physical-token.sh` kullanılır — bkz.
[Fiziksel token uçtan uca testi](docs/physical-token-smoke-test.md). Script
stack'i başlatmaz/kapatmaz ve PIN kullanmaz.

Linux host hazırlığı, production override sırası, hotplug davranışı ve sorun
giderme için
[Fiziksel USB token passthrough](docs/deployment-docker-compose.md#fiziksel-usb-token-passthrough).

### PKCS#11 modülü (satıcı tarafından sağlanır)

SealForge **PKCS#11-agnostiktir** — hiçbir satıcı modülü paketlenmez,
adlandırılmaz veya onaylanmaz. Worker imajı OpenSC'yi (`opensc-pkcs11.so`)
**varsayılan modül** olarak içerir; bu nedenle CCID uyumlu token'ların çoğu ek
modül ayarı olmadan çalışır. Satıcı modülü kullanmak için Linux `.so` dosyasını
`./pkcs11/` altına koyun (worker'a `/usr/lib/pkcs11` olarak **read-only** mount
edilir) ve container içindeki tam yolu (örn.
`/usr/lib/pkcs11/<satici-modulu>.so`) Admin → Settings → Signing bölümündeki
**pkcs11.modules** ayarına ekleyin. Admin → Tokens bu modülleri OpenSC ile
birlikte tarar ve kaydedilen token'ın modül/slot/seri/üretici kimliğini,
kaynak kütüphaneyi ve okunabilir bütün sertifikaların tam envanterini
veritabanına yazar. Modül, slot, sertifika ve timestamp URL için environment
override **yoktur**; bu ayarlar PostgreSQL'deki runtime configuration
kayıtlarıdır (`pkcs11.modules`, `signing.timestamp_url`).

- **Test edilen:** SoftHSM (geliştirme ve CI) ve ticari bir EV code-signing USB
  token (açık kaynak PKCS#11 modülü ile; ARM64 proof-of-concept, gerçek EV
  imzası).
- **Açık kaynak seçenek:** [OpenSC](https://github.com/OpenSC/OpenSC) birçok
  akıllı kart ve USB token'ı destekleyen `opensc-pkcs11.so` modülünü sağlar.
  Worker imajı `opensc-pkcs11` paketini zaten içerir — varsayılan OpenSC için
  hiçbir ek ayar gerekmez. Üçüncü taraf modüller ve satıcıları için
  **sorumluluk kabul edilmez**; bağlantı yalnızca kolaylık amacıyla verilir.
- **Ticari middleware:** uyumluluk operatörün sağladığı modüle bağlıdır;
  SealForge hiçbir satıcı modülünü paketlemez, adlandırmaz veya onaylamaz.

> **Modül mimarisi:** operatör modülü bir Linux paylaşımlı kütüphanesi olmalıdır
> (`.so`, Windows `.dll` değil) ve **Docker Engine mimarisiyle** eşleşmelidir
> (x86_64 host → x86_64 `.so`; arm64 host → arm64 `.so`). Varsayılan OpenSC
> modülü imajla birlikte geldiği için mimarisi her zaman uyumludur. Uyumsuz
> modül, Health sayfasında nedeniyle birlikte modül yükleme hatası olarak
> gösterilir (örn. *wrong architecture*, *not a valid shared library*) — token
> kartı ayrıntılarına bakın.

---

## Dokümantasyon

- [Architecture](docs/architecture.md)
- [Security Model](docs/security-model.md)
- [Docker Compose Deployment](docs/deployment-docker-compose.md)
- [API Reference](docs/api.md)
- [Signing Permissions tasarımı ve sözleşmesi](docs/signing-permissions-design.md)
- [Signing Permissions yükseltme rehberi](docs/signing-permissions-upgrade.md)
- [Operations Guide](docs/operations.md)
- [Local Development & Debugging](docs/development.md)
- [PIN File Guide](docs/pin-file-guide.md)
- [Trust Store Guide](docs/trust-store-guide.md)
- [Fiziksel token uçtan uca testi](docs/physical-token-smoke-test.md)
- [Release Signing and Bootstrap Trust](docs/release-signing.md)
- [Changelog](CHANGELOG.md)

---

## Güncel kapsam

| Alan | Yetenek |
|------|-----------|
| Artifact tipleri | `.exe` `.dll` `.msi` `.nupkg` |
| İmzalama aracı | Jsign (worker imajında paketli) |
| Anahtar erişimi | Kayıtlı PKCS#11 token + sertifika kullanma permission'ı (ENV'den seçilmez) |
| Deployment | Docker Compose (4 uzun ömürlü servis + one-shot CA init; fiziksel USB erişimi için ayrı pcscd sidecar) |
| API | Submit → durum yokla → indir (yalnız asenkron) |
| Auth | Parola + TOTP MFA, LDAP realm'leri, API anahtarları (scope'lu) |
| Admin UI | Kullanıcılar, MFA reset, LDAP realm'leri, API client'ları, Signing Permissions, işler, audit, Tokens, health, Settings |

### Güncel sınırlar

SealForge **tek-worker, tek-host**'tur ve kapsamı bilinçli olarak dar tutar:

| Alan | Sınır |
|------|-----------|
| Zararlı yazılım taraması | Yalnız `NoOpScanner` placeholder'ı — gerçek AV entegrasyonu yok |
| Worker | Tek worker; çoklu worker orkestrasyonu yok |
| Depolama | Yalnız lokal dosya sistemi — S3/Azure Blob yok |
| TLS | Container'lar arasında mTLS yok |
| MFA | Yalnız TOTP — FIDO2/WebAuthn/passkey yok |
| Token'lar | Tek etkin fiziksel token; token başına çoklu sertifika ve permission desteklenir, çoklu token V2 kapsamındadır |
| NuGet | `.nupkg` içeriği için çıkarma/iç imzalama/yeniden paketleme yok |
| CI eklentileri | Jenkins/GitLab/TeamCity'ye özel uç veya eklenti yok |
| SignTool | Microsoft SignTool dahil değil (Windows-only araç; worker Linux) |

### Planlanan

| Alan | Yön |
|------|-----------|
| Zararlı yazılım taraması | Mevcut scanner arayüzü arkasında gerçek AV entegrasyonu |
| Depolama | S3/Azure Blob artifact arka uçları |
| Auth | FIDO2/WebAuthn/passkey desteği |
| Token'lar | Çoklu token ve token başına çoklu anahtar |

---

## Güvenlik sınırları

| Bileşen | Erişir | Erişmemeli |
|-----------|----------|----------------|
| `nginx` | HTTPS sonlandırma, yönlendirme | Token, PIN, PKCS#11, Jsign |
| `sealforge-web` | REST API, Admin UI, DB | Token, PIN, PKCS#11, Jsign |
| `sealforge-worker-ca-init` | Operatör onaylı CA girdisi, üretilen CA store | Ağ, PIN, token, PKCS#11 |
| `sealforge-pcscd` (fiziksel USB yolu) | `/dev/bus/usb`, PC/SC socket volume; güvenilen APDU yolu | Ağ, PIN dosyası, PKCS#11 middleware, artifact'lar |
| `sealforge-worker-jsign` | Jsign, PKCS#11, şifreli PIN zarfı (pin-store) ve kısa ömürlü lease, artifact'lar, salt-okunur PC/SC socket | USB aygıtları, root, capability'ler, genel portlar |
| `postgres` | İşler, audit, kullanıcılar, config | Token PIN'i |

Ayrıntılar için [Security Model](docs/security-model.md).

---

## Lisans

SealForge [Apache License 2.0](LICENSE) ile lisanslanmıştır.

Üçüncü taraf bileşenler (örn. Jsign, OpenSC, SoftHSM, MudBlazor, .NET,
PostgreSQL) kendi lisansları altında kalır — runtime'da dağıtılan bileşenler
için [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md), tam malzeme listesi
için [THIRD-PARTY-SBOM.md](THIRD-PARTY-SBOM.md) dosyasına bakın.
