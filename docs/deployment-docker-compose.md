# SealForge deployment — Docker Compose

## Genel bakış

SealForge, tek-host deployment için referans bir Docker Compose yapılandırması
ile gelir. Donanım token ile imzalama birincil production yoludur. Fiziksel
USB token için USB override'ı zorunludur; onsuz temel stack, yazılım token'lı
geliştirme ve CI içindir.

| Dosya | Kullanım |
|------|----------|
| `docker-compose.yml` (temel) | Geliştirme, test, özel build'ler |
| `docker-compose.prod.yml` (override) | Production — değiştirilemez pre-built Docker Hub imaj digest'leri |
| `docker-compose.usb.yml` (fiziksel token override) | Ayrı bir pcscd sidecar üzerinden zorunlu least-privilege USB token erişimi |

**Kullanım:**

```bash
# Yazılım token'lı geliştirme / CI (kaynaktan build)
docker compose up -d

# Fiziksel USB token ile yerel doğrulama
docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d

# İmaj-register ön kontrolünden sonra fiziksel USB token ile production
bash deploy/scripts/verify-production-images.sh
# Script, korumalı register'daki üç digest değişkenini gerektirir.
docker compose -f docker-compose.yml -f docker-compose.prod.yml -f docker-compose.usb.yml up -d
```

## Servisler

| Servis | İmaj | Public port | Amaç |
|---------|-------|-------------|---------|
| `nginx` | Build (lokal) / değiştirilemez `docker.io/semihkiroglu/sealforge:nginx-<version>@sha256:<register-digest>` (production) | 443 (HTTPS) | TLS sonlandırma, web'e yönlendirme |
| `sealforge-web` | Build (lokal) / değiştirilemez `docker.io/semihkiroglu/sealforge:web-<version>@sha256:<register-digest>` (production) | yok (iç) | REST API, Admin UI |
| `sealforge-worker-ca-init` | Aynı değiştirilemez worker imajı | yok; `network_mode: none` | Yalnız root, one-shot CA doğrulama/import (paylaşılan trust volume'üne) |
| `sealforge-pcscd` | Aynı değiştirilemez worker imajı | yok; `network_mode: none` | Fiziksel token override'ıyla etkinleşen özel USB/CCID kaynak yöneticisi |
| `sealforge-worker-jsign` | Build (lokal) / değiştirilemez `docker.io/semihkiroglu/sealforge:worker-jsign-<version>@sha256:<register-digest>` (production) | yok (yalnız iç 8081) | Non-root Jsign imzalama/doğrulama ve token durumu; pcscd'ye yalnız Unix socket üzerinden erişir |
| `postgres` | postgres:16-alpine | yok (iç) | Veritabanı |

## Proxy trust sınırı

İki Compose dosyası da servisleri özel `172.30.0.0/24` ağına koyar. Reverse
proxy sabit `172.30.0.2` adresini kullanır ve Web servisi bu adresi tek
non-loopback forwarded-header proxy'si olarak güvenilir sayar. Web servisi
host'a doğrudan yayınlanmaz.

Nginx, `X-Forwarded-For` başlığını istemcinin verdiği zincire eklemek yerine
socket peer adresiyle (`$remote_addr`) değiştirir. ASP.NET Core ardından
forwarded headers'ı yalnız doğrudan peer, yapılandırılmış güvenilen proxy
sınırıyla eşleştiğinde uygular. `ForwardedHeaders:KnownNetworks` içine geniş
özel ağ aralıkları eklemeyin — meğer ki o aralıktaki her adres operatör
kontrollü bir proxy olsun.

## Ön koşullar

1. **Linux Docker Engine** 24+ ve **Docker Compose** 2.24.4+ (`!reset` merge
   tag'leri production ve USB override'larında kullanılır). İmzalı local-build
   installer yolu x86_64 ve arm64 destekler. Şu an register'a kayıtlı
   pre-built production imajları **yalnız linux/arm64** destekler; amd64
   manifesti yayınlanıp register'a eklenene kadar production override'ını
   amd64'te kullanmayın. Fiziksel USB token hotplug, systemd ve udev bulunan
   bir Linux host gerektirir.
2. **Fiziksel USB güvenlik token'ı** — production imzalama için gereklidir.
3. **PKCS#11 middleware** (operatörün sağladığı `.so` dosyası) — paketlenmez.
4. **`.env` sırrı gerekmez** — `INTERNAL_API_SECRET` ve SecretProtector
   anahtarı ilk açılışta `sealforge-secret-init` tarafından otomatik
   provision edilir (bkz. [SecretProtector anahtarı](#secretprotector-anahtarı)).
5. **SecretProtector anahtarı** — otomatik provision edilir (aşağı bakın).
6. **Trust sertifikaları** — sertifika zinciri kurulumu için CA sertifikaları.
7. **Reverse proxy için HTTPS sertifikası** — bkz.
   [TLS/HTTPS yapılandırması](#tlshttps-yapılandırması).

> **PIN yönetimi:** production **PIN dosyası gerektirmez**. PIN bir kez
> Admin → Tokens UI'sinde girilir ve worker'ın `pin-store` volume'ünde
> tarayıcı-şifreli zarf olarak saklanır. Düz metin `token_pin` dosya akışı
> **kaldırılmıştır** — PIN dosyası yok, `secrets/` mount'u yok ve geliştirme
> fallback'i yok (bkz. [PIN rehberi](pin-file-guide.md)).

## Dizin yerleşimi

```
sealforge-deployment/
├── docker-compose.yml
├── docker-compose.prod.yml    (override — Docker Hub imajları)
├── docker-compose.usb.yml     (zorunlu — fiziksel USB token sidecar)
├── .env
├── certs/
│   ├── fullchain.pem        (HTTPS sertifikası — production; TLS bölümüne bakın)
│   └── key.pem              (HTTPS sertifika özel anahtarı — production)
├── deploy/
│   └── nginx/
│       └── default.conf
├── deploy/scripts/
│   └── verify-production-images.sh  (kimlik doğrulamalı değiştirilemez-imaj ön kontrolü)
├── pkcs11/
│   └── your-module.so       (PKCS#11 middleware'iniz — isteğe bağlı)
├── trust/
│   ├── ca-bundle.crt
│   └── ...                  (ek CA sertifikaları — isteğe bağlı; boş = yalnız sistem CA'ları)
├── tests/ci/
│   └── smoke-test-usb-token.sh
└── artifacts/                (paylaşılan volume)

> Sırlar (`INTERNAL_API_SECRET`, `sealforge_protector_key`) `app-secrets`
> **named volume**'ünde yaşar ve one-shot `sealforge-secret-init` servisi
> tarafından otomatik provision edilir — `secrets/` host dizini gerekmez.
```

## Yapılandırma

Deployment dizininde bir `.env` dosyası oluşturun:

```env
# INTERNAL_API_SECRET ve SecretProtector anahtarı ilk açılışta one-shot
# sealforge-secret-init servisi tarafından otomatik üretilir — buraya girdi
# gerekmez (aşağıdaki "SecretProtector anahtarı" bölümüne bakın).

# PostgreSQL
POSTGRES_USER=postgres
POSTGRES_PASSWORD=change-me

# Worker: dizin mount override'ları (Docker host yolları)
# Satıcı PKCS#11 modüllerini ./pkcs11/ altına koyun ve container içi yollarını
# Admin → Settings → Signing (pkcs11.modules) ayarına yazın. Modül, slot,
# sertifika, PIN ve timestamp URL environment değişkeni DEĞİLDİR; bunlar
# PostgreSQL'deki runtime configuration kayıtlarıdır ve Admin arayüzünden
# yönetilir (PKCS11_DIR yalnızca read-only mount yolunu seçer).
# PKCS11_DIR=./pkcs11
# TRUST_DIR=./trust

# Değiştirilemez Docker Hub production imaj sözleşmesi (değerler korumalı
# release register'ından gelir; ön kontrol eksik/bozuk değerleri reddeder)
# SEALFORGE_IMAGE_VERSION=<current-release-tag>
# SEALFORGE_WEB_IMAGE_DIGEST=<64 lowercase hex characters>
# SEALFORGE_WORKER_IMAGE_DIGEST=<64 lowercase hex characters>
# SEALFORGE_NGINX_IMAGE_DIGEST=<64 lowercase hex characters>
```

> **Production'da PIN:** production yolu yalnız tarayıcı-şifreli PIN zarfı
> saklar. Operatör PIN'i bir kez Admin → Tokens sayfasında girer
> (WebCrypto → worker'ın RSA açık anahtarı → `pin-store` volume'ünde şifreli
> zarf). Düz metin `token_pin` dosya akışı **kaldırılmıştır** — PIN dosyası
> yok, `secrets/` mount'u yok, geliştirme fallback'i yok.

## Production deployment kontrol listesi

Production override'ı (`docker-compose.prod.yml`) **sırlar konusunda
fail-closed**'dur: `POSTGRES_USER`, `POSTGRES_PASSWORD` ve `WORKER_DB_PASSWORD`
Compose'un `${VAR:?error}` sözdizimini kullanır; bu nedenle biri ayarsız veya
boşsa `docker compose config` açık bir hatayla durur. Stack, asla
`docker-compose.yml`'deki bilinen geliştirme varsayılanlarıyla (`postgres` /
`sealforge_worker_pw`) başlayamaz. (`INTERNAL_API_SECRET` artık bu listede
değildir — `sealforge-secret-init` tarafından otomatik provision edilir.)

Her production deploy öncesi kontrol listesi:

1. **Korumalı imaj register'ını doğrulayın** — repo, Docker Hub kimlik
   bilgisi veya canlı digest değeri içermez. Operatör kontrollü deployment
   host'unda, token'ı bir workflow'a ya da komut argümanına koymadan kimlik
   doğrulayın:
   ```bash
   docker login docker.io
   export SEALFORGE_IMAGE_VERSION=<current-release-tag>
   export SEALFORGE_WEB_IMAGE_DIGEST='<web index digest from the protected register>'
   export SEALFORGE_WORKER_IMAGE_DIGEST='<worker index digest from the protected register>'
   export SEALFORGE_NGINX_IMAGE_DIGEST='<nginx index digest from the protected register>'
   bash deploy/scripts/verify-production-images.sh
   ```
   Ön kontrol; kimlik doğrulamalı registry erişimini, exact tag-to-register
   digest bağını ve yalnız `linux/arm64` içeren platform kümesini doğrular.
   amd64 host'ları ve mevcut register için arm64 dışı manifestleri reddeder.
   Production Compose dosyasında bir digest'i asla tag-only referansla
   değiştirmeyin.
2. **Üretilecek sır dosyası yok** — `INTERNAL_API_SECRET` ve SecretProtector
   anahtarı ilk açılışta `sealforge-secret-init` tarafından otomatik provision
   edilir. Rotasyon/otomasyon için ilk başlatmadan önce değer sabitleyebilirsiniz
   (bkz. [SecretProtector anahtarı](#secretprotector-anahtarı)).
3. **`.env`'de gerçek DB kimlik bilgilerini ayarlayın** — asla dev
   varsayılanlarını kullanmayın. Güçlü rastgele parolalar üretin:
   ```bash
   openssl rand -base64 24   # POSTGRES_PASSWORD ve WORKER_DB_PASSWORD için kullanın
   ```
   Web ve worker, `WORKER_DB_PASSWORD` üzerinde anlaşmalıdır (web, başlangıçta
   least-privilege `sealforge_worker` rolünü oluşturur).
4. **Birleştirilmiş production modelini doğrulayın** (herhangi bir imaj
   digest'i veya sır eksikse durur):
   ```bash
   docker compose -f docker-compose.yml -f docker-compose.prod.yml config --quiet
   ```
   Beklenen: register değerleri ve sırlar ayarlıyken exit code 0; herhangi bir
   değer ayarsız/boşken zorunlu interpolation hatasıyla sıfırdan farklı.
5. **İlk açılıştan sonra `app-secrets` volume'ünü yedekleyin** —
   `INTERNAL_API_SECRET` ve SecretProtector anahtarını tutar (bkz.
   [SecretProtector anahtarı](#secretprotector-anahtarı)).
6. **PKCS#11 modülünü ve trust sertifikalarını yerleştirin** — `pkcs11/` ve
   `trust/`, [Hassas mount sınırları](#hassas-mount-sınırları) başlığına göre.
7. **Reverse proxy için HTTPS sertifikası** — bkz.
   [TLS/HTTPS yapılandırması](#tlshttps-yapılandırması).

## SecretProtector anahtarı

`sealforge_protector_key` dosyası, DB'de saklanan sırları (MFA TOTP sırları,
LDAP bind kimlik bilgileri vb.) korur.

**Otomatik provisioning (varsayılan):** one-shot `sealforge-secret-init`
servisi anahtarı ilk açılışta `app-secrets` named volume'üne üretir
(`Worker__InternalApiSecret` ile birlikte). Anahtar **tam olarak 32 ham rastgele
byte**'tır (PEM, Base64, hex veya metin formatları reddedilir). Web ve worker
volume'ü salt okunur mount eder; protector anahtarını yalnız Web okur.

**Sabitleme / rotasyon (isteğe bağlı):** kendi anahtarınızı vermek için ilk
başlatmadan önce volume içeriğini oluşturun:

```bash
# app-secrets volume'ünü kendi değerlerinizle tohumlayın (idempotent —
# mevcut dosyaların üzerine bootstrap asla yazmaz)
docker run --rm -v sealforge_app-secrets:/run/sealforge-secrets \
  -e SECRETS_DIR=/run/sealforge-secrets \
  --entrypoint /bin/sh mcr.microsoft.com/dotnet/sdk:10.0 -c \
  'mkdir -p /run/sealforge-secrets && openssl rand -out /run/sealforge-secrets/sealforge_protector_key 32 && chmod 0400 /run/sealforge-secrets/sealforge_protector_key'
```

### Doğrulama

```bash
# Çalışan web container'ı içinde anahtar dosyasının tam 32 byte olduğunu doğrulayın
docker compose exec sealforge-web wc -c /run/sealforge-secrets/sealforge_protector_key
# Beklenen çıktı: 32 /run/sealforge-secrets/sealforge_protector_key
```

Bu anahtar yalnız web container'ına mount edilir — worker ona erişmez.
**`app-secrets` volume'ünü yedekte tutun** (örn. `docker run --rm -v
sealforge_app-secrets:/src -v "$PWD":/dst alpine cp -a /src /dst/app-secrets`).
Kaybolursa mevcut TOTP sırları ve LDAP bind kimlik bilgileri kurtarılamaz.

## DataProtection anahtarı kalıcılığı

ASP.NET DataProtection anahtarları web container'ı içinde
`/var/lib/sealforge/dataprotection-keys` altında saklanır. Production'da bu
yola kalıcı bir volume mount edin; böylece yeniden başlatmada "ephemeral key"
uyarısı oluşmaz ve şifreli kimlik doğrulama/oturum cookie'leri container
yeniden başlatmaları arasında korunur. Geliştirme compose dosyası varsayılan
olarak container'ın geçici dosya sistemini kullanır — anahtarlar yeniden
başlatmada yeniden üretilir; bu local/test akışları için kabul edilebilir.

## Deployment adımları

### Yazılım token ile geliştirme / CI (kaynaktan build)

```bash
# 1. Deployment dosyalarını klonlayın
git clone <repo> sealforge
cd sealforge

# 2. Ortamı hazırlayın
cp .env.example .env
nano .env   # parolaları ve ayarları yapılandırın (INTERNAL_API_SECRET + protector anahtarı otomatik üretilir)

# 3. Üretilecek sır dosyası yok — one-shot sealforge-secret-init servisi
#    INTERNAL_API_SECRET ve sealforge_protector_key'i ilk açılışta app-secrets
#    volume'üne provision eder. (PIN asla dosya değildir: Admin → Tokens'ta
#    girin; worker tarayıcı-şifreli zarfı saklar.)

# 4. PKCS#11 middleware'i yerleştirin
cp /path/to/your-module.so pkcs11/   # PKCS#11 modülünüz

# 5. Trust sertifikalarını yerleştirin (public CA malzemesi; capless CA init tarafından okunabilir)
cp /path/to/ca-bundle.crt trust/
chmod 0755 trust && chmod 0644 trust/*.crt

# 6. TLS modu: varsayılan external'dır (./certs/fullchain.pem + ./certs/key.pem gerekir).
#    Production sertifikası olmayan local/demo/lab için açıkça ayarlayın:
#    export SEALFORGE_TLS_MODE=local-self-signed
#    Ayrıntılar için TLS/HTTPS yapılandırması bölümüne bakın.

# 7. Başlatın (imajları lokalde build eder)
docker compose up -d --build

# 8. Doğrulayın
docker compose ps
curl -k https://localhost/health
```

> Local SoftHSM geliştirmesi aynı stack'i override dosyası olmadan kullanır:
> `docker compose up -d --build`, ardından SoftHSM token PIN'ini bir kez
> Admin → Tokens'ta girin. SoftHSM token kurulum adımları için
> [Yerel geliştirme ve hata ayıklama](development.md) bölümüne bakın.

### Fiziksel USB token ile production (operatörün yayınladığı değiştirilemez imajlar)

Repo, Docker Hub imajlarını GitHub Actions'tan bilinçli olarak yayınlamaz.
Release operatörü imajları ayrı kontrol edilen bir makinede build edip push
eder, her imaj index digest'ini korumalı release register'ına kaydeder ve
digest değerlerini deployment bundle'ıyla dağıtır.

```bash
# 1. Deployment dosyalarını klonlayın
git clone <repo> sealforge
cd sealforge

# 2. Ortamı, sırları, middleware'i ve trust'ı hazırlayın (yukarıdakiyle aynı)
#    Fiziksel token'ı aşağıdaki host prosedürüyle takın.

# 3. Operatör host'unda private Docker Hub reposuna kimlik doğrulayın.
#    Bu kimlik bilgisini GitHub Actions'a veya komut argümanına koymayın.
docker login docker.io

# 4. Değerleri korumalı release register'ından yükleyin.
export SEALFORGE_IMAGE_VERSION=<current-release-tag>
export SEALFORGE_WEB_IMAGE_DIGEST='<web index digest>'
export SEALFORGE_WORKER_IMAGE_DIGEST='<worker index digest>'
export SEALFORGE_NGINX_IMAGE_DIGEST='<nginx index digest>'

# 5. Fail-closed kimlik doğrulamalı digest ve platform ön kontrolü.
bash deploy/scripts/verify-production-images.sh

# 6. Değiştirilemez imaj referansları ve USB token passthrough ile başlatın.
docker compose -f docker-compose.yml -f docker-compose.prod.yml \
  -f docker-compose.usb.yml up -d

# 7. Doğrulayın
docker compose -f docker-compose.yml -f docker-compose.prod.yml \
  -f docker-compose.usb.yml ps
tests/ci/smoke-test-usb-token.sh --prod
curl -k https://localhost/health
```

Production imaj referansları her zaman bu biçimdedir:

```text
docker.io/semihkiroglu/sealforge:web-<version>@sha256:<web-index-digest>
docker.io/semihkiroglu/sealforge:worker-jsign-<version>@sha256:<worker-index-digest>
docker.io/semihkiroglu/sealforge:nginx-<version>@sha256:<nginx-index-digest>
```

`SEALFORGE_IMAGE_VERSION` is mandatory in production mode; all three digest
variables remain mandatory. Bir tag, release-register digest'i olmadan Compose
interpolation'ı tarafından reddedilir. Mevcut register yalnız linux/arm64
manifestleri içerir; amd64 desteği bir amd64 manifesti yayınlanıp register
bağımsız olarak güncellenene kadar iddia edilmemeli veya etkinleştirilmemelidir.

Varsayılan installer yolu bilinçli olarak değişmemiştir: imzalı temel Compose
kaynağını kullanır ve lokal build yapar. Production override'ı ayrı ve açık
bir operatör yoludur.

Mevcut değiştirilemez imaj bileşenleri:

| İmaj | Değiştirilemez referans biçimi |
|-------|----------------------------|
| `sealforge-web` | `docker.io/semihkiroglu/sealforge:web-<version>@sha256:<web-index-digest>` |
| `sealforge-worker-jsign` | `docker.io/semihkiroglu/sealforge:worker-jsign-<version>@sha256:<worker-index-digest>` |
| `sealforge-nginx` | `docker.io/semihkiroglu/sealforge:nginx-<version>@sha256:<nginx-index-digest>` |

Docker Hub reposu mevcut release sözleşmesinde private'tır. Tüketici, ön
kontrolden önce `docker login docker.io` ile kimlik doğrulamalıdır; anonim
pull desteklenen bir fallback değildir. Ön kontrol; registry kimlik
doğrulaması, digest lookup veya kayıtlı linux/arm64 platformu eksikse
başarısız olur.

## Hassas mount sınırları

Güvenlik açısından hassas kaynaklar bilinçli olarak one-shot CA importer,
uzun ömürlü non-root worker ve özel pcscd sidecar arasında bölünmüştür:

| Kaynak | Servis | Container yolu | Mod |
|----------|---------|----------------|------|
| `app-secrets` (`sealforge-secret-init` provision eder) | web + worker | `/run/sealforge-secrets` | `ro` (init `rw`) |
| `pin-store` (şifreli PIN zarfı) | yalnız `sealforge-worker-jsign` | `/var/lib/sealforge/pin` | `rw` |
| `${PKCS11_DIR:-./pkcs11}` | yalnız `sealforge-worker-jsign` | `/usr/lib/pkcs11` | `ro` |
| `${TRUST_DIR:-./trust}` | yalnız `sealforge-worker-ca-init` | `/etc/ssl/certs/sealforge` | `ro` |
| `ca-store` | CA init / worker | `/etc/ssl/certs` | init `rw`; worker `ro` |
| `/dev/bus/usb` | yalnız `sealforge-pcscd` | `/dev/bus/usb` | device `rwm` |
| `pcscd-socket` | pcscd / worker | `/run/pcscd` | pcscd `rw`; worker `ro` |

Yalnız root çalışan `sealforge-worker-ca-init` servisinin ağı yoktur, tüm Linux
capability'lerini düşürür, gerçek entrypoint'i olarak
`/usr/local/bin/sealforge-import-trust.sh` çalıştırır, paylaşılan CA store'u
yeniden oluşturur ve çıkar. Onaylanan sertifikalar paylaşılan volume'de mode
`0644` ile saklanır. Worker ardından bu store'u salt okunur mount eder ve
doğrudan UID/GID `1654:1654` olarak başlar; trust import etmez ve asla root
çalışmaz.

Docker, named volume mount'ları için taşınabilir bir per-container `noexec`
bayrağı sunmaz (`ro,noexec` Docker tarafından reddedilir). Bu nedenle
SealForge; salt-okunur worker mount'unu, root sahipli `0644` sertifika
dosyalarını, salt-okunur root dosya sistemini, `cap_drop: ALL` ve
`no-new-privileges:true` kombinasyonunu kullanır. Politikası çekirdek
`MS_NOEXEC` bayrağını gerektiren Linux host'larda `ca-store`'u
`noexec,nodev,nosuid` mount edilmiş operatör yönetimli bir dosya sistemiyle
destekleyin; bu mount host'a özgüdür ve her host'ta operatör tarafından
yapılandırılmalıdır.

Import, yenileme ve doğrulama prosedürleri için
[Trust Store rehberi](trust-store-guide.md)'ne bakın.

## Fiziksel USB token passthrough

### Mimari ve güvenlik sınırı

Kullanıcının PKCS#11 modülü yalnız imzalama worker'ında mount kalır. Uyumlu
CCID USB güvenlik token'ları için modül PC/SC client arayüzünü kullanır;
gerçek USB okuyucuya `libccid` ve `pcscd` sahiptir. SealForge, gerekli PKCS#11
arayüzünü sunan her fiziksel token/modül çiftini destekler ve şu yolu kullanır:

```text
USB güvenlik token'ı
        │  /dev/bus/usb (yalnız character-device major 189)
        ▼
sealforge-pcscd (root UID, ALL capability düşürülmüş, salt-okunur rootfs,
                  ağ yok, PIN yok, vendor PKCS#11 modülü yok)
        │  /run/pcscd/pcscd.comm, pcscd-socket üzerinde
        ▼
sealforge-worker-jsign (UID 1654, socket volume ro, cap_drop ALL,
                         salt-okunur rootfs, USB aygıt eşlemesi yok)
```

`docker-compose.usb.yml`, `/dev/bus/usb` dizinini bütünüyle sidecar'a map eder
ve device cgroup'una `c 189:* rwm` ekler. Dizin düzeyindeki eşleme,
çıkar/tak sonrasında yeni bus/device node'larının görünür kalmasını sağlarken
wildcard minor kuralı yeni atanan USB minor'larına izin verir. Device
cgroup'ları bir allowlist'tir, Unix-mode bypass'ı değildir: tipik bir root
sahipli USB node'u UID 1654 tarafından okuma/yazma açılamaz. Bu nedenle özel
sidecar normal owner bit'lerinin geçerli olması için UID 0 olarak çalışır,
ancak **tüm** capability'leri düşürür; imzalama worker'ı non-root kalır ve
aygıt eşlemesi almaz.

Bu, sidecar'a Docker host'unda görünen tüm USB aygıtlarına erişim verir,
yalnızca token'a değil; telafi edici kontroller özel süreci, ağ namespace'inin
olmaması, sır ve artifact'ların bulunmaması, sıfır capability ve salt-okunur
root dosya sistemidir.

`privileged: true` hiçbir servis tarafından kullanılmaz ve desteklenen bir
fallback değildir. İmzalama worker'ı asla doğrudan `/dev/bus/usb` almamalıdır.

> **Fiziksel kabul kapısı:** repo CI'ı token olmadan birleştirilmiş Compose
> modelini, pcscd socket sınırını ve non-root client'ı doğrular. Operatörün
> fiziksel token'ı veya PKCS#11 modülüyle uyumluluğu kanıtlamaz. Production
> öncesi operatör, PIN'siz smoke testi aşağıdaki adımlarla production token'ı
> takılı bir Linux Docker Engine host'unda bir kez çalıştırmalıdır.

### Linux host prosedürü

1. Engine ve Compose sürümlerini doğrulayın:

   ```bash
   docker version
   docker compose version   # 2.24.4 veya üzeri olmalı
   ```

2. Token'ı takın ve Linux'un USB character-device node'ları oluşturduğunu
   doğrulayın:

   ```bash
   lsusb
   test -d /dev/bus/usb
   find /dev/bus/usb -type c -print
   ```

3. Worker mimarisiyle eşleşen PKCS#11 modülünü `./pkcs11/your-module.so`
   konumuna koyun (SealForge ile birlikte gelmez) ve container içi yolunu
   Admin → Settings → Signing (`pkcs11.modules`) ayarına ekleyin —
   `/usr/lib/pkcs11/your-module.so`. Environment override yoktur.

4. Host'un kendi `pcscd`'si okuyucuyu zaten almışsa, container deployment'ı
   süresince durdurun (paylaşılan host'larda kalıcı devre dışı bırakmayın):

   ```bash
   sudo systemctl stop pcscd.socket pcscd.service
   ```

5. USB stack'i başlatın ve PIN'siz fiziksel-token smoke testini çalıştırın:

   ```bash
   docker compose -f docker-compose.yml -f docker-compose.usb.yml up -d --build
   tests/ci/smoke-test-usb-token.sh
   ```

6. SealForge okuyucuyu artık kullanmıyorsa, durdurulmuşsa host servisini geri
   açın:

   ```bash
   sudo systemctl start pcscd.socket pcscd.service
   ```

### Production imajları

USB override'ını en sonda tutun; böylece açık profile reset'i pcscd'yi
etkinleştirir ve production override'ı worker, CA init ve pcscd servislerine
pre-built worker imajını verir:

```bash
docker compose \
  -f docker-compose.yml \
  -f docker-compose.prod.yml \
  -f docker-compose.usb.yml \
  up -d

tests/ci/smoke-test-usb-token.sh --prod
```

`tests/ci/verify-compose-usb.py` token olmadan çalıştırılarak birleştirilmiş
güvenlik sözleşmesi doğrulanabilir ve production servislerinin lokal `build`
tanımı içermediği teyit edilebilir.

### Hot-plug behavior

Dizin düzeyindeki aygıt eşlemesi ve major-189 cgroup kuralı değişen USB minor
numaralarında da geçerlidir. Token'ı önce host katmanında yeniden takın.

**Sınırlı doğrudan pcscd restart (birincil):** USB reader yeniden takılması,
yalnızca çalışan `sealforge-pcscd` container'ı yeniden başlatılarak toparlanır.
Host udev/systemd helper'ı, sabitlenmiş Compose project/service etiketleriyle
tam olarak bir çalışan hedef seçer ve doğrudan, sınırlı bir Docker restart
çalıştırır:

```text
timeout 5s docker --host unix:///run/docker.sock restart <pcscd-container-id>
```

Bu bilinçli olarak doğrudan bir container işlemidir, Compose işlemi değildir.
pcscd'yi yeniden başlatır; böylece açılışta tüm USB bus'ları yeniden
numaralandırır ve Docker `depends_on` restart davranışını signing worker'ına
yaymaz. Worker container'ı, süreç-yerel anahtarı ve PIN lease'i worker boştayken
dolayısıyla dokunulmamış kalır. Restart sonrası helper aktif
`--pcsc-reachability-child` probe'unu en fazla iki kez çalıştırır ve
`SEALFORGE_HOTPLUG_RESULT=verified|failed|timeout` yayar.

Helper, systemd `TimeoutStartSec=15` bütçesinin altında kalır: hedef keşfi için
2 saniye + restart için 5 saniye + doğrulama için 2'şer saniyelik 2 deneme +
0.5 saniye timeout payı yaklaşık 11.5 saniyedir.

**Manuel toparlama (udev/systemd olmadan):** pcscd container'ını doğrudan
yeniden başlatın, asla bağımlılık yayan bir Compose restart ile değil:

```bash
timeout 5s docker restart sealforge-pcscd-1
```

Doğrudan restart desteklenen USB toparlama mekanizmasıdır; çünkü pcsc-lite'ın
sinyal tabanlı reader yolu yalnız seri okuyucuları kapsar ve bu container
deployment'ında USB bus'larını yeniden taramaz. pcsc-lite `2.4.1` kaynak
build'i worker runtime'ı için pinlenmiş kalır, ancak bu sinyal davranışını
değiştirmez.

> **`docker compose restart sealforge-pcscd` KULLANMAYIN.** Worker
> `depends_on.sealforge-pcscd.restart: true` bildirir; bu nedenle düz bir
> Compose restart signing worker'ına yayılır. Varsayılan geçici PIN modunda
> worker restart'ı süreç-yerel RSA anahtarını kaybeder ve PIN'in yeniden
> girilmesini gerektirir. Helper'ın doğrudan restart'ı veya
> `docker compose restart --no-deps sealforge-pcscd` worker'ı dokunulmamış
> tutar.

### udev/systemd hotplug kurulumu

SealForge; root sahipli bir udev kuralı, systemd oneshot servisi ve bağımsız
bir helper scripti içerir. Birlikte CCID USB-device add olaylarını algılar ve
tam olarak bir çalışan pcscd sidecar'ını sınırlı bir doğrudan restart ile
yeniler. Bu, signing worker'ı yeniden başlatmadan fiziksel token yeniden
takıldıktan sonra manuel müdahale ihtiyacını ortadan kaldırır.

**Kurulan dosyalar:**

| Artifact | Hedef yol | Sahip / Mod |
|----------|-------------|-------------|
| Hotplug helper | `/usr/local/libexec/sealforge/pcscd-hotplug-rescan` | `root:root 0750` |
| udev kuralı | `/etc/udev/rules.d/99-sealforge-token.rules` | `root:root 0644` |
| systemd unit | `/etc/systemd/system/sealforge-pcscd-hotplug.service` | `root:root 0644` |
| Proje dosyası | `/etc/sealforge/pcscd-project` | `root:root 0644` |

**Kurulum:**

```bash
sudo deploy/scripts/sealforge-hotplug-install.sh install
```

Installer:

- root ayrıcalığı gerektirir
- symlink'lenmiş hedef yolları reddeder
- dünya-yazılabilir veya root sahipli olmayan üst zinciri reddeder
- her artifact'ı yukarıdaki sabit sahiplik ve modla kurar
- `udevadm control --reload-rules` ve `systemctl daemon-reload` çalıştırır
- kurulan yolları ve başlangıç servis durumunu basar

**Doğrulama:**

```bash
systemctl status sealforge-pcscd-hotplug.service
journalctl -u sealforge-pcscd-hotplug.service --no-pager -n 20
tests/ci/verify-hotplug-contracts.sh
```

**Kaldırma / geri alma:**

```bash
sudo deploy/scripts/sealforge-hotplug-install.sh uninstall
```

Bu, dört artifact'ı da kaldırır ve udev ile systemd'i yeniden yükler.

**Minimum pcsc-lite sürümü:** SealForge, worker imajında pcsc-lite 2.4.1 veya
üzerini pinli tutar. Kaynak build, sidecar için desteklenen PC/SC runtime'ı
sağlar; doğrudan restart, pcscd başlarken USB okuyucuları yeniden
numaralandırır — sinyal tabanlı reader işlemesinden bağımsız olarak. Dockerfile
hem release tag'ini hem SHA256 hash'ini pinler. Runtime sürümünü doğrulayın:

```bash
tests/ci/verify-pcscd-version.sh
```

**USB override zorunluluğu:** fiziksel USB deployment'ları
`docker-compose.usb.yml` override'ını GEREKTİRİR. pcscd sidecar'ı profile ile
kapılıdır (temel compose'da `profiles: [usb]`) — USB override olmadan
başlamaz. Fiziksel-token deployment'larında her Compose komutuna her zaman
`-f docker-compose.usb.yml` ekleyin.

### USB sorun giderme

- **`/dev/bus/usb` yok:** Compose'u başlatmadan önce host'un aygıtı gördüğünü
  (`lsusb`) doğrulayın.
- **pcscd sidecar unhealthy:** `docker compose -f docker-compose.yml -f
  docker-compose.usb.yml logs --tail 100 sealforge-pcscd` inceleyin. Health
  check `/run/pcscd/pcscd.comm` gerektirir.
- **`LIBUSB_ERROR_BUSY`, `Resource busy` veya reader claim hatası:** host
  `pcscd`/akıllı kart servisini durdurun ya da aygıtı diğer tüketiciden ayırın.
  Bir USB arayüzü iki kaynak yöneticisi tarafından sahiplenilemez.
- **Socket var ama reader listelenmiyor:** `docker compose -f
  docker-compose.yml -f docker-compose.usb.yml exec sealforge-pcscd dpkg-query
  -W libccid` ile `libccid` varlığını doğrulayın; ardından token'ı yeniden
  takın ve sidecar'ı yeniden başlatın.
- **Reader görünüyor ama PKCS#11 slot numaralandırması başarısız:** modülün
  container içi yolunu (Admin → Settings → `pkcs11.modules`) ve mimarisini
  doğrulayın; bağımlılıkları uyumlu bir Linux ortamında
  `ldd ./pkcs11/your-module.so` ile inceleyin. Windows DLL'i Linux
  container'a kopyalamayın.
- **Compose bilinmeyen `!reset` tag'i bildiriyor:** Docker Compose'u 2.24.4
  veya üzerine yükseltin. Tag'i `privileged: true` ile değiştirmeyin.
- **Smoke test "no present token" bildiriyor:** token'ı yeniden takın ve
  testi tekrar çalıştırın. Script bilinçli olarak PIN kullanmaz ve hiçbir
  zaman login olmaz.

### Üst kaynak referansları

- [Docker Compose: `devices` ve `device_cgroup_rules`](https://docs.docker.com/reference/compose-file/services/#devices)
- [Docker Engine: runtime privilege ve Linux devices](https://docs.docker.com/engine/containers/run/#runtime-privilege-and-linux-capabilities)
- [pcsc-lite `pcscd(8)`](https://manpages.debian.org/bookworm/pcscd/pcscd.8.en.html)

## TLS/HTTPS yapılandırması

SealForge, TLS sonlandırma için Nginx kullanır. Reverse proxy başlangıçta
sertifika metadata'sını doğrular, kopyalar ve enjekte eder.

### TLS modları

| Mod | Env değeri | Varsayılan | Kullanım |
|------|-----------|---------|----------|
| External (production) | `external` | **Evet** | Bir CA'dan production sertifikaları (public, private veya kurumsal AD CS). |
| Local self-signed | `local-self-signed` | Hayır | Local dev, demo veya lab ortamları. Otomatik self-signed sertifika üretir. |

`SEALFORGE_TLS_MODE` ile ayarlanır:

```bash
# Varsayılan (external):
docker compose up -d

# Local self-signed'a açık geçiş:
SEALFORGE_TLS_MODE=local-self-signed docker compose up -d
```

`local-self-signed` modunda Nginx, 365 gün geçerli bir self-signed sertifika
üretir ve kalıcı `nginx-local-certs` volume'ünde saklar. Container yeniden
başlatıldığında sertifika zaten varsa aynısı kullanılır. **Bu mod yalnız local
geliştirme, demo veya lab ortamları içindir — production'da kullanılmaz.**

### Sertifika sağlama (production)

`external` (production) modu için sertifikanızı ve özel anahtarınızı
`./certs/` altına koyun:

| Dosya | Varsayılan yol | Amaç |
|------|-------------|---------|
| Full chain sertifikası | `./certs/fullchain.pem` | Ara CA zincirleri dahil X.509 sertifikası |
| Özel anahtar | `./certs/key.pem` | TLS özel anahtarı (sertifikayla eşleşmelidir) |

**Eski fallback:** `fullchain.pem` bulunamazsa Nginx geriye dönük uyumluluk
için `./certs/sealforge.crt` ve `./certs/sealforge.key` dosyalarına düşer.

**Private/internal CA desteği:** SealForge iç deployment'lar için
tasarlanmıştır. AD CS, diğer private/internal CA'lar veya kurumsal PKI
tarafından verilen sertifikalar tamamen desteklenir. Public/global CA gerekmez.

**İstemci tarayıcı trust'ı:** SealForge, istemcilerin sertifikayı veren CA'ya
güvendiğini **doğrulayamaz**. Operatör, sertifikayı veren CA'nın kök
sertifikasını tüm istemci makinelere (tarayıcılar, CI/CD runner'ları, API
tüketicileri) kurmalıdır. Bu, internal PKI deployment'ları için standarttır.

### Sertifika doğrulama (fail-closed)

Başlangıçta Nginx entrypoint'i şu kontrolleri yapar ve herhangi biri
başarısızsa **hatayla çıkar**:

1. **Dosya varlığı** — sertifika ve anahtar dosyaları yapılandırılmış
   yollarda var.
2. **Parse geçerliliği** — sertifika geçerli X.509 olarak parse edilir;
   anahtar RSA veya EC olarak parse edilir.
3. **Public-key eşleşmesi** — sertifika ve anahtar aynı public key'i paylaşır
   (SHA-256 digest karşılaştırması).
4. **Geçerlilik dönemi** — `notBefore` geçmişte; `notAfter` gelecekte.
5. **SAN eşleşmesi** — subjectAltName, `DNS:<SEALFORGE_PUBLIC_URL_HOST>`
   içerir. Uyuşmazlık ölümcül hatadır.

Tüm kontroller **fail-closed**'dur: herhangi bir hata Nginx'in başlamasını
engeller; güvensiz veya yanlış yapılandırılmış TLS durumu oluşamaz.

### Runtime sertifikaları

Başlangıçta Nginx, doğrulanmış sertifika ve anahtarı `/run/nginx-certs/`
(tmpfs mount) altına kopyalar. Nginx bu runtime kopyalarını kullanır, canlı
mount edilen girdi dosyalarını **değil**. Bu şu anlama gelir:

- **Başlangıçtan sonra dosya değişiklikleri hot-apply edilmez.** `./certs/`
  içindeki sertifika dosyalarını değiştirirseniz Nginx bunları otomatik
  almaz.
- **Sertifikayı değiştirmek için:** nginx container'ını **ve** sealforge-web
  container'ını yeniden başlatın. Yalnız Nginx yeni sertifikayla yeniden
  başlarsa, Web/API değişen TLS fingerprint'ini algılar ve sealforge-web de
  yeniden başlatılana kadar imzalama işlerini engeller (bkz.
  [TLS metadata önbelleği](#tls-metadata-önbelleği)).

### TLS özel anahtar sınırı

TLS özel anahtarını **yalnız nginx container'ı** mount eder:

| Container | TLS sertifika/anahtar erişimi |
|-----------|-------------------|
| `nginx` | `./certs/` mount eder (salt okunur). TLS sonlandırma için sertifika ve anahtara erişir. |
| `sealforge-web` | TLS sertifika veya anahtar dosyalarını **asla** mount etmez. Yalnız proxy başlıklarıyla public metadata alır. |
| `sealforge-worker-jsign` | TLS sertifika veya anahtar dosyalarını **asla** mount etmez. TLS anahtar erişimi yoktur. |

Bu izolasyon, Web veya Worker container'ları ele geçirilse bile TLS özel
anahtarının korunmasını sağlar.

### Proxy metadata başlıkları

Nginx, Web container'ına **yalnız public** TLS metadata'sını geçirmek için
şu başlıkları enjekte eder:

| Başlık | İçerik | Sır içerir mi? |
|--------|---------|-------------------|
| `X-SealForge-Tls-Mode` | `external` veya `local-self-signed` | Hayır |
| `X-SealForge-Tls-Subject` | Sertifika subject DN'i | Hayır |
| `X-SealForge-Tls-Issuer` | Sertifika issuer DN'i | Hayır |
| `X-SealForge-Tls-Not-Before` | Geçerlilik başlangıcı | Hayır |
| `X-SealForge-Tls-Not-After` | Geçerlilik bitişi | Hayır |
| `X-SealForge-Tls-Fingerprint-Sha256` | DER sertifikasının SHA-256 parmak izi | Hayır |
| `X-SealForge-Tls-San-Matches-Public-Url` | `true`/`false` | Hayır |
| `X-SealForge-Tls-Self-Signed` | `true`/`false` | Hayır |

**Bu başlıklar sır içermez.** Özel anahtar hiçbir zaman HTTP başlıklarında
veya ortam değişkenlerinde açığa çıkmaz.

Web container'ı bu başlıkları **yalnız güvenilen IP'lerden** kabul eder
(loopback, RFC 1918 özel aralıkları, link-local ve unique-local IPv6). Public
IP'lerden gelen başlıklar sessizce yok sayılır.

### TLS metadata önbelleği

Web container'ı, başlangıçtan sonraki ilk güvenilen proxied istekten TLS
sertifika metadata'sını önbelleğe alır. Önbelleğe alındıktan sonra:

- Her gelen proxied istekte fingerprint karşılaştırılır.
- Fingerprint değişirse (sertifika sealforge-web yeniden başlatılmadan
  değiştirilmişse), servis yeni imzalama işlerini engelleyen bir **blocker**
  ayarlar.
- Blocker mesajı şudur: *"TLS certificate changed after SealForge Web startup. Restart sealforge-web so the application can re-validate and cache the active TLS certificate before signing resumes."*
- Blocker'ı temizlemek için ikisini birlikte yeniden başlatın:
  ```bash
  docker compose restart nginx sealforge-web
  ```
- 30 gün içindeki sertifika expiry'si ayrıca health panelinde uyarı üretir
  (engelleyici değil).

## Önemli notlar

- Web container'ı PIN dosyasını, PKCS#11 modülünü veya Jsign'i **mount
  etmemelidir**.
- Worker **hiçbir public port** yayınlamaz.
- Reverse proxy tek public servistir.
- Upload boyutu `SEALFORGE_MAX_UPLOAD_SIZE` ile ayarlanır (varsayılan `1024m`,
  üst sınır `4096m`). Geçersiz veya üst sınırı aşan değerler web container'ının
  başlangıçta çıkmasına neden olur. Nginx reverse proxy'si uyumlu limit ile ön
  yapılandırılmıştır (`client_max_body_size 1029m` — 1024m + multipart
  başlıkları için 5 MiB pay).
- Hiçbir vendor PKCS#11 middleware'i paketlenmez — deployment kendisi mount eder.
- Jsign, worker imajında sürüm pinlemesiyle paketlenir.
- Production Docker Hub imajları yalnız ayrı kontrol edilen çevrimdışı operatör
  süreci tarafından yayınlanır; GitHub workflow'u secret'sız bir bildirimdir.
  buildx yayın sınırı için [Release Signing and Bootstrap Trust](release-signing.md)
  dosyasına bakın.
- Production tüketicileri korumalı release register'ından üç imaj index
  digest'ini sağlamalı ve `deploy/scripts/verify-production-images.sh`
  çalıştırmalıdır; anonim registry erişimi ve değiştirilebilir tag-only
  referanslar desteklenmez.
