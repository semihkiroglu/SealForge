# SealForge güvenlik modeli

## Genel bakış

SealForge **bileşen izolasyonu** tabanlı bir güvenlik modeli kullanır. Docker
Compose servis sınırları; hangi bileşenin imzalama sırlarına, kriptografik
malzemeye, artifact'lara, duruma ve genel trafiğe erişebileceğini sınırlar. Bu
sınırlar blast radius'u küçültür; ele geçirilmiş bir Docker host'una veya
deployment yöneticisine karşı sandbox değildir.

Bu doküman güvenlik invariant'larını bilinen uygulama boşluklarından ayırır.
Bir kontrol, yalnızca bir domain tipi veya UI var olduğu için etkin sayılmaz.

## Tehdit modeli

### Korunan varlıklar

- PKCS#11 imzalama özel anahtarları ve token PIN'i
- Reverse proxy'nin kullandığı TLS özel anahtarı
- SecretProtector anahtarı, DataProtection anahtarları, korumalı MFA/LDAP
  verisi, parola hash'leri, API-key hash'leri, recovery kodları ve
  setup/reset malzemesi
- Girdi ve imzalı artifact'lar, artifact hash'leri, signing permission'lar ve
  job durumu
- Audit/access kayıtları ve PostgreSQL operasyonel verisi

### Tehdit aktörleri ve giriş noktaları

- Reverse proxy, login/setup akışları ve REST API'yi hedefleyen kimliksiz ağ
  istemcileri
- Dosya gönderme izni olan, ancak bozuk veya kötü niyetli artifact
  gönderebilen kimlikli API istemcileri
- Bileşen sınırlarını aşmaya çalışan ele geçirilmiş Web veya worker süreçleri
- Mount edilmiş PIN, middleware, trust, TLS veya artifact yollarına yazma
  erişimi olan operatörler ya da saldırganlar
- Credential-stuffing, API-key kötüye kullanımı, replay, kaynak tüketimi ve
  artifact tahrifatı denemeleri

### Trust varsayımları ve sınırları

- Docker host'u, Docker daemon'ı, deployment yapılandırması, imaj tedarik
  zinciri ve host yöneticileri güvenilirdir. Host-root veya Docker-daemon
  ele geçirmesi container mount sınırlarını geçersiz kılar ve kapsam dışıdır.
- PKCS#11 token'ı, firmware'i ve deployment tarafından sağlanan vendor
  middleware güvenilirdir. SealForge kötü niyetli bir PKCS#11 modülüne veya
  fiziksel olarak ele geçirilmiş bir token'a karşı koruma sağlamaz.
- Fiziksel USB deployment'larında `sealforge-pcscd` da imzalama trust
  zincirindedir: PKCS#11 middleware'inin ürettiği PIN doğrulama trafiği dahil
  token APDU'ları onun Unix socket'inden geçer. Sidecar PIN dosyasını mount
  etmez; ancak ele geçirilmiş bir PC/SC süreci APDU verisini gözleyebilir.
  Ağsız, sırsız, salt-okunur ve sıfır capability sınırı bu riski azaltır,
  yok etmez.
- CA-init trust mount'undan başarıyla içe alınan her CA sertifikası worker
  tarafından güvenilir sayılır. Base ve production Compose host kaynağını
  `${TRUST_DIR:-./trust}` ile seçer; bu dizine yazanlar dolayısıyla güvenlik
  yöneticisidir.
- V1 tek-host, tek-worker deployment'tır. API ve etkileşimli login rate
  limiter'ları bellektedir ve Web süreci yeniden başladığında sıfırlanır.
- Artifact volume'ü ve PostgreSQL için disk şifreleme deployment
  sorumluluğundadır; SealForge şeffaf volume/veritabanı şifrelemesi sağlamaz.
- `NoOpScanner` varsayılan tarayıcıdır ve `Skipped` döner. Kötü amaçlı yazılım
  koruması değildir; yetkili gönderenlere buna göre güvenilmeli ya da gerçek
  bir tarayıcı sağlanmalıdır.

## Güvenlik sınırları

| Bileşen | Erişebilir | Erişememeli |
|-----------|-----------|----------------|
| `nginx` | Genel HTTPS trafiği ve aktarım halindeki upload'lar; TLS sertifikası/özel anahtarı; Web'e gönderilen public TLS metadata'sı | Token PIN'i, PKCS#11 modülü, Jsign, imzalama özel anahtarları, PostgreSQL kimlik bilgileri, worker'a özel trust dosyaları |
| `sealforge-web` | REST/Admin UI; PostgreSQL; SecretProtector anahtarı; DataProtection anahtarları; public TLS metadata'sı; upload, tip algılama, retention ve kapılı indirme için paylaşılan artifact depolama | Token PIN'i, PKCS#11 modülü, Jsign, TLS özel anahtarı, imzalama özel anahtarları |
| `sealforge-worker-ca-init` | İncelenmiş public CA girdisi; üretilen CA store | PIN (düz metin), PKCS#11 modülü, token, artifact'lar, ağ |
| `sealforge-pcscd` (yalnız USB) | USB/CCID aygıtı; güvenilen PC/SC APDU yolu; socket volume | PIN dosyası mount'u, vendor PKCS#11 modülü, artifact'lar, ağ |
| `sealforge-worker-jsign` | PostgreSQL kuyruk/audit durumu; Jsign; PKCS#11 middleware; şifreli PIN zarfı ve kısa ömürlü PIN lease'i; worker trust store'u; paylaşılan artifact depolama; token üzerinden imzalama işlemleri | Genel ağ portları, etkileşimli oturum sırları, API-key oluşturma, SecretProtector anahtarı, DataProtection anahtarları, TLS özel anahtarı |
| `postgres` | Job'lar, lease'ler, audit/access event'leri, kullanıcılar, API client'ları, korumalı MFA/LDAP verisi, signing permission'lar ve runtime config | Düz metin PIN, TLS/imzalama özel anahtarları, SecretProtector/DataProtection anahtarları, artifact byte'ları, düz metin parolalar/API key'ler/MFA veya LDAP sırları |

## PIN ve gizli veri koruması

- Ham token PIN'i **hiçbir koşulda** veritabanında,
  appsettings'te, ortam değişkeni değerinde, Web/API belleğinde, Admin UI
  durumunda, loglarda, audit kayıtlarında veya API yanıtlarında saklanmaz.
- **PIN saklama:** PIN, tarayıcı tarafında şifrelenmiş bir AES-GCM zarfı olarak
  (`/var/lib/sealforge/pin/encrypted-pin.blob`) tutulur. Şifreleme,
  `EncryptedPinStore` içinde üretilen RSA-2048 anahtarıyla yapılır; özel
  anahtar süreç-yereldir ve worker'dan çıkmaz. Kalıcılık `token.pin_persist`
  runtime ayarıyla yönetilir.
- **PIN materializasyonu:** Düz metin PIN, talep üzerine `/dev/shm` altında
  kısa ömürlü, yalnız owner erişimli (0400) bir lease dosyasına çözülür. Lease
  dizini tmpfs (`size=16m`) üzerindedir. `SecretFileMaterializer` lease
  byte'larını silmeden önce sıfırla üzerine yazar.
- **Çalışma zamanında** düz metin PIN yalnız worker süreç belleğinde ve geçici
  `/dev/shm` lease'inde bulunur. Uygulama PIN düz metnini kalıcı bir dosya
  sistemine, snapshot'a veya veritabanı yüzeyine asla yazmaz.
- **Host root / aynı UID erişimi:** Tehdit modeli, host root'un veya worker
  UID'sine sahip bir sürecin süreç belleğini ve `/dev/shm` içeriğini
  okuyabileceğini kabul eder — bu aktörlerden mutlak PIN gizliliği garanti
  edilmez ve hiçbir zaman iddia edilmemiştir. Güvenlik hedefi görünürlük ve
  belgelenmiş davranıştır, fiziksel imkânsızlık değildir.
- **Swap riski:** Deployment host'unda etkin swap varsa çekirdek bellek
  baskısı worker süreç sayfalarını (PIN düz metni dahil) swap aygıtına
  taşıyabilir. Worker container swap'ı cgroup düzeyinde engellenir
  (`docker-compose.yml` içinde `mem_limit` = `memswap_limit`), ancak host swap
  bir deployment konusudur. Worker her durum yoklamasında `/proc/swaps`
  okur; host swap algılandığında health endpoint'i `SWAP_DETECTED` uyarısı
  yayınlar (severity `Warning`, `Critical` değil — yalnız tavsiye niteliğinde,
  imzalamayı engellemez).
- **Jsign entegrasyonu:** Jsign komutu `--storepass file:<lease-path>` alır;
  ham PIN süreç argümanlarına asla konmaz.
- Şifreli zarf deployment akışı için [PIN rehberi](pin-file-guide.md)'ne
  bakın. Düz metin PIN dosyası akışı ve geliştirme fallback'i **kaldırılmıştır**.

## Token / anahtar koruması

- İmzalama özel anahtarları PKCS#11 token'ında kalır; Jsign imzalama
  işlemlerini deployment tarafından sağlanan middleware üzerinden ister.
- Compose yalnızca `PKCS11_DIR` ile host dizinini read-only olarak
  `/usr/lib/pkcs11/` altına mount eder; modül seçimi environment değişkeni
  değildir. Worker, OpenSC varsayılanı ile `pkcs11.modules` runtime
  kaydındaki modülleri birlikte tarar (kayıt Admin → Settings → Signing'den
  yönetilir).
- Jsign'e SunPKCS11 konfigürasyonu `--keystore` olarak verilir (worker bunu
  yetkilendirilmiş modül/slot ayarlarından kısa ömürlü bir dosya olarak
  üretir) ve sertifikanın PKCS#11 `CKA_LABEL`'ı `--alias` olarak geçirilir.
  Modül/slot/sertifika environment override'ları kaldırılmıştır; hedef
  sertifika iş başına yetkilendirmeden gelir ve sessizce başka bir
  sertifikayla değiştirilemez.
- İmzalamadan önce `Pkcs11KeyAccessProvider` yetkilendirilmiş modülü yükler,
  kimlik doğrulamalı bir PKCS#11 oturumu açar ve oturumu kapatır. Worker
  tek-iş parçalı çalıştığı ve bazı modüller OS-locking initialization'ı
  reddettiği için tek-iş parçalı (single-threaded) başlatma kullanır.
- `KeyAccessState`, sanitize edilmiş bir admin-inceleme soft-lock'u tutar ve
  tam onay ifadesi isteyen MFA-fresh re-enable UI'si sunar. Zaten kilitli
  durum, bir sonraki işi artifact hazırlığından veya yeni bir token
  oturumundan önce engeller.
- Başarısız preflight oturumu anahtarı soft-lock'a alır. Preflight sonrası;
  açık bir PKCS#11/oturum kodu, PIN veya parola kimlik doğrulama terimi ya da
  provider kimliği ile sınıflandırılan bir Jsign hatası token'ı yeniden
  açmadan hemen soft-lock uygular; sınıflandırılamayan bir imzalama hatası bir
  oturum yeniden kontrolü yapar ve yalnızca bu kontrol de başarısızsa
  soft-lock uygular. Otomatik tekrar yoktur; MFA-fresh admin re-enable
  gerekir.

## Artifact imza doğrulaması

- EXE, DLL ve MSI artifact'ları `osslsigncode verify` ile doğrulanır. Worker,
  yeniden oluşturulmuş sistem CA bundle'ını hem `-CAfile` (imzalayan zincir)
  hem `-TSA-CAfile` (timestamp imzalayan zincir) olarak geçirir.
- Başarı için sıfır süreç çıkış durumu ile açık başarılı imzalayan-zinciri ve
  timestamp doğrulama çıktısı gerekir. Eksik, başarısız veya atlanmış
  timestamp doğrulaması fail-closed sonuçlanır; worker hiçbir zaman
  `-ignore-timestamp` geçmez.
- NUPKG artifact'ları `dotnet nuget verify --all <artifact.nupkg>` ile
  doğrulanır; bu, worker sistem trust store'unu kullanan NuGet imza ve trust
  doğrulamasını uygular.
- Doğrulayıcı süreç çıktısı audit kayıtlarına kopyalanmaz. Hatalar
  saklanmadan önce sanitize edilir ve imzalama, timestamp ve doğrulamanın
  tamamı başarılı olana kadar iş indirilebilir olmaz.

## Artifact koruması

- Web servisi yüklenen girdileri yazar ve kapılı çıktıları sunar; worker
  girdileri okur ve imzalı çıktıları yazar. Bu nedenle iki bileşen de aynı
  artifact depolamaya ihtiyaç duyar; artifact depolama **paylaşımlıdır**,
  worker'a özel bir sır mount'u değildir.
- İmzalama, timestamp ve doğrulamanın tamamı başarılı olmadıkça imzalı
  artifact'lar **indirilemez**.
- `SigningJob.MarkReadyForDownload` ve `DownloadGate`, iş üç aşamanın ardından
  `ReadyForDownload` durumuna ulaşmadıkça fail-closed davranır.
- Doğrulama/araç hatası işi indirilemez bırakır; doğrulanmamış çıktı indirme
  ucu üzerinden asla sunulmaz.
- Başarısız, iptal edilmiş, doğrulaması düşmüş ve kısmen işlenmiş artifact'lar
  retention politikasına göre temizlenir.
- Artifact byte'ları Docker host'u ve paylaşılan volume'ü mount eden her
  servis tarafından okunabilir. Dosya sistemi izinleri, host şifrelemesi,
  yedekleme yönetimi ve volume izolasyonu deployment sorumluluğundadır.

## API güvenliği

- Eşzamanlı `sign-and-wait` ucu yoktur.
- Durum yanıtları `downloadAvailable` veya `downloadUrl` gibi kolaylık alanları
  içermemelidir.
- API client'ları yalnızca `Authorization` başlığındaki Bearer şemasıyla
  kimlik doğrular; query-string ve alternatif başlık API anahtarları kabul
  edilmez.
- Ham API anahtarları yalnızca oluşturma anında gösterilir ve hash olarak
  saklanır. API client'ları hiçbir zaman etkileşimli admin claim'i almaz.
- Kimlik doğrulama; anahtar biçimi/hash'ini, etkinlik durumunu, süresini, IP
  allowlist'ini ve istemci başına bellek içi 60 saniyede 100 istek limitini
  kontrol eder.
- API key kimlik doğrulama başarı/başarısızlığı, bozuk veya eksik Bearer
  kimlik bilgileri, rate-limit reddi ve IP allowlist reddi access event'i
  olarak kaydedilir.
- V1 API uçları işlem için gereken `submit`, `status` veya `download`
  scope'unu bildirir ve uygular; scope metadata'sı olmayan bir uç fail-closed
  davranır.
- `X-Forwarded-For` yalnızca ASP.NET Core'un güvenilen-proxy middleware'i
  tarafından işlenir. Web servisi yalnızca loopback'e ve açıkça yapılandırılmış
  proxy adres/ağlarına güvenir; doğrudan Web erişimi özel ağ başlıklarına
  güvenmez.
- Web servisini yalnızca reverse proxy açığa çıkarmalıdır. Compose, reverse
  proxy'ye sabit bir iç adres atar ve bu adresi Web servisinin güvenilen
  proxy'si olarak yapılandırır.

## Bootstrap ve veritabanı restore

- `POST /api/setup/restore` bilinçli olarak anonimdir ve antiforgery kapalıdır;
  ancak **tek kullanımlık setup kodu ister** (`X-Setup-Code` başlığı). Kod
  eksik/bozuksa `401`, yalnızca kurulum hâlâ gerekliyken kullanılabilir ve
  ilk başarılı doğrulamada tüketilir.
- Kurulum öncesi dönemi ayrıcalıklı bir bootstrap penceresi olarak görün: ağ
  erişimini kısıtlayın, kurulumu veya restore'u hemen tamamlayın ve
  başlatılmamış bir deployment'ı güvensiz bir ağa açık bırakmayın.
- Kurulum restore yolu sınırlı boyutta bir PostgreSQL custom-format dump
  kabul eder ve `pg_restore` çalıştırır; başarılı restore kurulumu tamamlandı
  olarak işaretler. Hata yanıtları yalnızca sanitize edilmiş çıktı
  içermelidir.
- Kimlikli `/admin/backup/download` ve `/admin/restore` rotaları etkileşimli
  admin politikası gerektirir. Veritabanı dump'ları operasyonel ve korumalı
  kimlik bilgisi durumu içerir; hassas yedek olarak saklanmalı, taşınmalı ve
  imha edilmelidir.
- Restore işlemleri maintenance moduna girer ve audit'lenir; ancak mevcut
  admin restore rotası ayrı bir beş dakikalık MFA-freshness kontrolü yerine
  normal admin oturum politikasına dayanır.

## Realm tabanlı etkileşimli kimlik doğrulama

- Etkileşimli kimlik doğrulama `AuthRealm` kaydı başına seçilir; global bir
  local/LDAP mod anahtarı yoktur.
- Yerleşik `local` realm başlangıçta oluşturulur/doğrulanır ve etkin kalmalı,
  login ekranında görünmelidir.
- Login sayfası yalnızca `Enabled` ve `LoginEnabled` ikisi de true olan
  realm'leri listeler. Seçilen realm ID'si sunucuya iletilir ve kimlik
  doğrulamadan önce yeniden doğrulanır.
- Local kimlikler ASP.NET Core parola hash'i ile doğrulanır. LDAP kimlikleri
  mevcut bir SealForge kullanıcısına bağlı açık kayıtlardır ve distinguished
  name taşır, dizin parolası asla.
- LDAP login, mevcut kullanıcının ve kimliğin etkin olmasını gerektirir, sonra
  bind işlemini `ILdapAuthenticator`'a devreder. Varsayılan provider LDAP
  erişilemezken fail-closed davranır; local-parola fallback'i denenmez.
- LDAP kullanıcıları otomatik provisioning edilmez ve local/LDAP kimlikleri
  kullanıcı adı veya e-posta ile asla birleştirilmez. LDAP grup üyeliği
  SealForge rollerine dönüştürülmez; yetkilendirme local `User` kaydında
  kalır.
- Her realm için parola login'i kayıtlı ve geçerli bir TOTP kodu gerektirir.
  LDAP recovery-code login'i V1'de reddedilir; böylece recovery, LDAP
  erişilebilirlik kontrollerini atlayamaz.
- Realm ID'si ve adı başarılı etkileşimli oturum claim'lerine ve audit
  metadata'sına girer. LDAP bind ayarları/sırları login UI'sine asla
  gönderilmez.

## Audit ve access event'leri

- Güvenlik audit event'leri PostgreSQL `audit_events` tablosunda saklanır.
- Worker imzalama yaşam döngüsü event'leri; imzalama denemesi başlangıcı,
  sign/timestamp/verify başarı veya başarısızlığı, ready-for-download
  tamamlanması, token soft-lock ve token/anahtar durumunun engellediği işler
  için audit'lenir.
- Yüksek hacimli API/access etkinliği ayrı olarak PostgreSQL `access_events`
  içinde tutulur.
- `GET /api/v1/signing-jobs/{jobId}` yoklaması access etkinliği olarak
  kaydedilir, atlanmaz.
- Access event'leri; endpoint, method, status, kaynak IP, request id,
  kimlikliyse API client id, job id ve varsa client correlation id içerir.
- Audit/access kayıtları API anahtarları, parolalar, token PIN'leri, TOTP
  sırları, recovery kodları, setup kodları, LDAP bind sırları, istek gövdeleri,
  özel anahtarlar veya artifact içerikleri içermemelidir.
- Admin parola reset kodu üretimi (admin tarafından) ve tüketimi (kullanıcı
  tarafından) yapılandırılmış audit kayıtlarıyla audit'lenir.
- Admin MFA reset'i `IAuditService` ile audit'lenir; stale-MFA retleri gerekçe
  ile `MfaResetDenied` olarak kaydedilir.
- Stale MFA nedeniyle reddedilen yüksek riskli admin işlemleri
  `PasswordResetCodeGeneratedDenied` olarak audit'lenir.
- Manual rate-limit unlock (`POST /admin/rate-limits/unlock`) `LoginRateLimitUnlocked`
  audit event'i olarak yayınlanır.
- Artifact retention süpürmeleri; silme/expiry/stale sayılarını taşıyan
  sistem düzeyi `RetentionSweepStarted`/`RetentionSweepCompleted` event'leriyle
  audit'lenir; süpürme hataları `RetentionSweepFailed` olarak kaydedilir.
- Etkileşimli parola login başarı ve başarısızlıkları gerekçe metadata'sıyla
  `InteractiveLoginSuccess`/`InteractiveLoginFailure` olarak audit'lenir.
- TOTP doğrulama hataları ve eksik TOTP `InteractiveLoginTotpFailure` olarak
  audit'lenir.
- Recovery code login başarı ve başarısızlıkları
  `InteractiveLoginRecoveryCodeSuccess`/`InteractiveLoginRecoveryCodeFailure`
  olarak audit'lenir.
- Yeni etkileşimli login blokları kimlik malzemesi içermeden
  `LoginRateLimitTriggered` olarak audit'lenir.
- MFA enrollment/re-enrollment başarıları ve doğrulama hataları
  `MfaEnrollmentSuccess`/`MfaEnrollmentFailure` olarak audit'lenir.
- PostgreSQL yedek oluşturma ve restore başlangıç/başarı/başarısızlıkları dump
  içeriği veya ham alt süreç çıktısı olmadan audit'lenir.
- Etkileşimli oturumlar 15 dakikalık idle timeout ve 60 dakikalık mutlak ömür
  uygular; kalıcı login ve sliding expiration kapalıdır.
- Mutlak oturum expiry'si `SessionTimeout`, idle expiry `IdleExpiry` olarak
  audit'lenir; metadata'da yalnızca güvenli kullanıcı ID'si ve expiry gerekçesi
  bulunur.
- Bootstrap istisnası: yeni üretilen initial setup kodu bir kez doğrudan
  container stdout'una basılır ve `ILogger` ya da audit/access depolamasından
  geçmez. Operatörler bootstrap loglarını hassas kabul etmeli ve kurulumu
  ivedilikle tamamlamalıdır.

## Web / Admin UI güvenliği

- Tüm etkileşimli kullanıcılar için zorunlu MFA: parola artı TOTP; uygun local
  kullanıcılar için tek kullanımlık recovery-code fallback'i. LDAP
  recovery-code login'i V1'de reddedilir.
- Yüksek riskli işlemler (token/anahtar re-enable, signing permission
  oluşturma/güncelleme) için **MFA tazelik zorlaması** vardır: admin son 5
  dakika içinde MFA doğrulaması tamamlamış olmalıdır
  (`AuthConstants.HighRiskActionMfaFreshnessWindow`). Taze olmayan MFA
  oturumları reddedilir.
- PIN hiçbir zaman düz metin olarak Web/Admin UI tarafında işlenmez:
  tarayıcı PIN'i worker'ın RSA açık anahtarıyla WebCrypto ile şifreler, sunucu
  yalnızca şifreli zarfı taşır.
- Runtime ayarları Admin arayüzünden yönetilir: PKCS#11 modül listesi
  (`pkcs11.modules`) ve RFC 3161 timestamp URL'i (`signing.timestamp_url`)
  Admin → Settings → Signing'de; token/slot/sertifika envanteri ve PIN Admin →
  Tokens'ta; sertifika kullanma yetkileri Admin → Signing Permissions'ta.
  Token/slot/sertifika seçimi environment değişkeni değildir.
- Token re-enable, doğru onay ifadesiyle MFA-doğrulamalı admin gerektirir.
- **Audit sanitizasyonu**: Tüm `AuditEvent` kayıtları oluşturulurken
  `SensitiveDataSanitizer`'dan geçer; API anahtarları, parolalar, token
  PIN'leri, TOTP sırları, LDAP bind sırları, recovery/setup/reset kodları,
  özel anahtarlar, dosya içerikleri, istek gövdeleri ve komut satırı sırları
  (`--storepass`) eşleşen desenler ayıklanır. Audit sözlüklerindeki hassas
  alan anahtarları `AuditEvent.SanitizeFields()` ile ayrıca kaldırılır.

## Docker Compose güvenlik sertleştirmesi

- `nginx`, host'a port yayınlayan tek servistir.
- Worker **hiçbir genel port** yayınlamaz ve doğrudan UID/GID `1654:1654`
  olarak başlar.
- **Worker iç API'si yalnız bridge ağındadır.** 8081 portunu host'a yayınlamak
  desteklenen bir deployment değildir. Web servisi worker'a yalnızca iç Docker
  ağı üzerinden, paylaşılan sırla (`X-Sealforge-Internal` başlığı) kimlik
  doğrulayarak erişir. Worker durum API'sine doğrudan host veya dış erişim bu
  sınırı atlar ve güvenlik modelinin dışındadır.
- **Web→worker bağlantısı düz HTTP'dir** (mTLS yok). Ele geçirilmiş bir Web
  container'ı bridge ağındaki PIN ile ilgili trafiği inceleyebilir; ancak tam
  ele geçirilmiş bir Web süreci zaten her admin oturumuna JavaScript keylogger
  enjekte edebilir. Web ile worker arasında tam mTLS, azaltacağı artık risk
  için orantısız bir maliyettir. Paylaşılan-sır kimlik doğrulaması ve
  bridge-only deployment invariant'ı V1 için kabul edilen koruma düzeyidir.
- Web container'ı PIN dosyasını, PKCS#11 modülünü, token aygıtını veya
  Jsign'i **mount etmemelidir**.
- Hiçbir servis `privileged: true` kullanmaz; bu kabul edilen bir token erişim
  fallback'i değildir.
- Fiziksel USB erişimi, özel `sealforge-pcscd` sidecar'ına izole edilmiştir.
  Sidecar `/dev/bus/usb` ve yalnız character-device major 189 alır; ağı,
  sırları, artifact'ları yoktur; read-only rootfs, `cap_drop: ALL` ve
  `no-new-privileges:true` uygular.
- Worker hiçbir USB aygıtı almaz. Salt-okunur `pcscd-socket` volume'ünü
  kullanır ve yalnız `docker-compose.usb.yml` seçildiğinde sidecar health
  check'ini bekler.
- Yalnız root çalışan `sealforge-worker-ca-init` servisi, ağı ve capability'si
  olmayan one-shot bir süreçtir. Trust girdisini doğrular, paylaşılan
  `ca-store`'u yazar ve worker başlamadan çıkar.
- Worker `ca-store`'u salt okunur mount eder. İçe alınan regular dosyalar
  root sahipli mode `0644`'tür; Docker'ın named volume'ler için taşınabilir
  bir per-mount `noexec` seçeneği yoktur.
- Salt-okunur bind/volume mount'ları container yazımlarını sınırlar; ancak
  ele geçirilmiş bir host'a veya Docker daemon'ına karşı koruma sağlamaz.

### udev / systemd / Docker hotplug trust sınırı

İsteğe bağlı USB token hotplug otomasyonu bir host-root çalıştırma zinciri
getirir:
`udev → systemd oneshot → helper → Docker socket → doğrudan pcscd container restart`.

- **Sınır:** udev kuralı yalnızca `TAG+="systemd"` ve sabit bir `SYSTEMD_WANTS`
  unit adı ekler. Komut satırına hiçbir aygıt özelliği (`%k`, `%p`, seri,
  model, vendor, product) veya kullanıcı kaynaklı argüman geçmez. Kural
  `RUN+=` kullanmaz.
- **Kayıp olmadan serileştirme:** systemd unit'i `StartLimitIntervalSec=0`
  ayarlar; helper root sahipli bir `/run` yolu üzerinde bloklamayan flock alır
  ve yalnızca sabitlenmiş Compose project/service etiketleriyle tanımlanan tam
  olarak bir çalışan pcscd container'ına etki eder. Böylece udev olay
  patlaması systemd start-rate limiti tarafından düşürülmek yerine helper
  tarafından serileştirilir. Doğrudan `docker restart` çağırır; Compose
  bağımlılık restart yayılımı imzalama worker'ını yeniden başlatamaz.
- **Timeout ve fail-closed:** helper sınırlı bir timeout kullanır
  (`TimeoutStartSec=15`); hedef keşfi için 2 saniye, doğrudan restart için
  5 saniye ve iki adet 2 saniyelik aktif PC/SC probe denemesi artı 0.5 saniye
  komut timeout payı (toplam yaklaşık 11.5 saniye). Docker çıktısı
  bastırılır, işlem sonrası doğrulama en fazla iki kez tekrarlanır ve helper
  sıfır ya da birden fazla eşleşen container'ı reddeder (exit 75).
- **Kurulum:** tüm artifact'lar root sahipli, dünya-yazılamaz dizinlerde
  yaşar (`/usr/local/libexec/sealforge/`, `/etc/udev/rules.d/`,
  `/etc/systemd/system/`). Kurulum symlink hedefleri ve dünya-yazılabilir üst
  zincirleri reddeder.
- **Worker/Web izolasyonu:** ne `sealforge-web` ne de `sealforge-worker-jsign`
  USB aygıt eşlemesi, Docker socket erişimi veya udev olay aboneliği alır.
  İmzalama worker'ı yalnızca salt-okunur paylaşılan PC/SC Unix socket'ini
  tüketir; Web servisinin PC/SC, USB veya Docker erişimi hiç yoktur.
- **Sahte CCID aygıtı (DoS):** udev eşleşmesi `ID_SMARTCARD_READER==1` artı
  `DEVTYPE==usb_device` kullanır. Bu, USB CCID arayüz sınıfı reklamına dayanan
  işlevsel bir filtredir — yetkilendirme sınırı DEĞİLDİR. CCID arayüzü
  reklamı yapan fiziksel olarak bağlı kötü niyetli bir USB aygıtı sınırlı
  helper işlemini tetikleyebilir. Sabit argümanlar, substitution olmaması,
  rate limiting ve kilit yanıtı serileştirir. Helper bir komut enjekte
  etmeye, yeni container başlatmaya veya Compose profili oluşturmaya
  zorlanamaz. Bu belgelenmiş bir kullanılabilirlik riskidir; gizlilik veya
  imzalama-yetkilendirme bypass'ı değildir.
- **Docker daemon eşdeğerliği:** helper'ın Docker Unix socket erişimi
  host-root eşdeğeridir. Daemon ve helper kurulum yolları host-root trust
  sınırının parçasıdır.

## Hassas worker, trust ve USB mount'ları

Host kaynak override'ları `docker-compose.yml` içinde tanımlıdır. Kaynaklar,
uzun ömürlü worker'ın asla root veya doğrudan aygıt erişimine ihtiyaç
duymaması için ayrılmıştır:

| Kaynak | Host/kaynak | Servis | Container yolu | Erişim |
|----------|-------------|---------|----------------|--------|
| Uygulama sırları (otomatik) | `app-secrets` (named volume, one-shot `sealforge-secret-init` yazar) | web + worker | `/run/sealforge-secrets/` | init `rw`; web/worker `ro` |
| Şifreli PIN store | `pin-store` (named volume) | yalnız worker | `/var/lib/sealforge/pin/` | `rw` |
| PIN lease tmpfs | tmpfs (bellek içi) | yalnız worker | `/dev/shm/sealforge-leases` | yalnız owner 0400 |
| PKCS#11 middleware | `${PKCS11_DIR:-./pkcs11}` | yalnız worker | `/usr/lib/pkcs11/` | `ro` |
| Trust girdisi | `${TRUST_DIR:-./trust}` | yalnız CA init | `/etc/ssl/certs/sealforge/` | `ro` |
| Üretilen trust | `ca-store` | CA init / worker | `/etc/ssl/certs/` | init `rw`; worker `ro` |
| USB bus | `/dev/bus/usb` | yalnız pcscd | `/dev/bus/usb` | device `rwm`, major 189 |
| PC/SC socket | `pcscd-socket` | pcscd / worker | `/run/pcscd` | pcscd `rw`; worker `ro` |

`PKCS11_DIR` yalnızca mount kaynağını seçer ve bind-mount hedeflerini
değiştirmez; container içi modül yolları `pkcs11.modules` runtime kaydından
gelir. Web↔worker iç API sırrı ve SecretProtector anahtarı, one-shot
`sealforge-secret-init` servisi tarafından `app-secrets` named volume'üne
(`/run/sealforge-secrets`) otomatik provision edilir ve Web ile worker'a salt
okunur mount edilir. PIN hiçbir zaman düz metin dosya değildir: production
deployment'ları `pin-store` volume'ündeki tarayıcı-şifreli zarfı kullanır;
eski `PIN_FILE` yolu ve fallback'i kaldırılmıştır. Trust girdisi yalnızca
incelenmiş CA malzemesini kabul eder. One-shot `.crt` import sözleşmesi için
[Trust Store rehberi](trust-store-guide.md)'ne, Linux USB prosedürleri için
[Deployment rehberi](deployment-docker-compose.md#fiziksel-usb-token-passthrough)'ne
bakın.

## Paylaşılan artifact depolama

Artifact depolama, tasarımı gereği Web/worker sınırını keser:

| Bileşen | Gerekli erişim |
|-----------|-----------------|
| `sealforge-web` | Yüklenen girdileri yaz, tipi incele, kapılı imzalı çıktıları sun, retention temizliği yap |
| `sealforge-worker-jsign` | Kuyruktaki girdileri oku, yerinde imzala, nihai çıktıları yaz, retention temizliği yap |

İki servis de artifact referanslarını aynı `artifacts` volume'ü üzerinden
`/var/lib/sealforge/artifacts` yolunda çözer; artifact depolama worker'a özel
bir sır mount'u olarak tanımlanmamalıdır.

## TLS özel anahtar sınırı

**TLS özel anahtarına yalnızca nginx container'ı (`nginx`) erişebilir.** TLS
sertifikası ve anahtar dosyaları Nginx'e `./certs/:/etc/nginx/certs:ro` ile
mount edilir. Başka hiçbir container `./certs/` altından bir yol mount etmez.

| Container | TLS anahtar erişimi | Mekanizma |
|-----------|---------------|-----------|
| `nginx` | **Evet** — `./certs/` ro mount eder, sertifika + anahtarı okur | Nginx `/etc/nginx/certs/` üzerinden okur |
| `sealforge-web` | **Hayır** — certs/ asla mount etmez | Yalnız HTTP başlıklarıyla public metadata alır |
| `sealforge-worker-jsign` | **Hayır** — certs/ asla mount etmez | TLS anahtar erişimi hiç yoktur |

Web container'ı **yalnız public** TLS metadata'sını (mode, subject, issuer,
geçerlilik, fingerprint, SAN eşleşmesi, self-signed bayrağı) `X-SealForge-Tls-*`
proxy başlıklarıyla alır. Bu başlıklar sır içermez — özel anahtar hiçbir zaman
HTTP başlıklarında, ortam değişkenlerinde veya yapılandırma dosyalarında
açığa çıkmaz.

### Sertifika değişimi

TLS sertifikası değiştirildiğinde:

1. Yeni sertifikayı almak için nginx container'ı yeniden başlatılmalıdır
   (`/run/nginx-certs/` altındaki runtime kopyaları hot-apply edilmez).
2. `sealforge-web` de yeniden başlatılmalıdır. Yalnız nginx yeni sertifikayla
   yeniden başlarsa, Web container'ı değişen fingerprint'i algılar ve imzalama
   işlerini bir blocker mesajıyla engeller.
3. İki container birlikte yeniden başlatılmalıdır:
   ```bash
   docker compose restart nginx sealforge-web
   ```

## İstemci trust'ı

SealForge, TLS sertifikasının kendi içinde tutarlı olduğunu doğrular
(sertifika + anahtar eşleşmesi, geçerli tarihler, SAN'ın public URL ile
uyumu); ancak istemcilerin sertifikayı veren CA'ya **güvendiğini doğrulayamaz**.
Özel/AD CS CA'lı iç deployment'larda operatörler, sertifikayı veren CA'nın kök
sertifikasını tüm istemci makinelere (tarayıcılar, CI/CD runner'ları, API
tüketicileri) kurmalıdır.

## Yalnız Web'de tutulan sır ve anahtar durumu

Production deployment, aşağıdaki malzemeyi yalnız Web tarafında tutar:

| Mount | Yol (web) | Amaç |
|-------|-----------|---------|
| SecretProtector anahtarı | `/run/sealforge-secrets/sealforge_protector_key` (`sealforge-secret-init` tarafından `app-secrets` içine provision edilir) | DB'de saklanan MFA/LDAP sır malzemesi için AES-256-GCM koruması |
| DataProtection key ring | `/var/lib/sealforge/dataprotection-keys` | Yeniden başlatmalar arasında ASP.NET Core cookie/DataProtection sürekliliği |

Worker aynı `app-secrets` volume'ünü salt okunur mount eder
(`Worker__InternalApiSecret` gerekir), ancak protector anahtarını asla okumaz.
`app-secrets` volume'ünü kaybetmek veya bu anahtarları migration/kurtarma
planı olmadan döndürmek cookie'leri geçersiz kılabilir ya da korumalı
veritabanı değerlerini okunamaz hale getirebilir. Volume'ü yedekleyin
([Deployment rehberi](deployment-docker-compose.md#secretprotector-anahtarı)).

## Bilinen güncel uygulama sınırları

Aşağıdaki notlar mevcut V1 kodu ve Compose dosyalarına karşı doğrulanmıştır.
Güvenlik garantisi değildirler; deployment'ı production-hazır saymadan önce
ele alınmalıdır:

1. **SecretProtector anahtar sözleşmesi:** Compose `sealforge_protector_key`
   dosyasını Web servisine mount eder ve dosya eksik/geçersizken fail-closed
   davranır. Local `Development`, `Testing` ve `IntegrationTest` host'ları
   yalnızca ortamın açıkça izin verdiği durumda deterministik fallback'i
   kullanabilir; production fallback'e asla izin vermez.
2. **Admin restore ve MFA tazeliği:** `/admin/restore` ayrı bir beş dakikalık
   MFA-freshness kontrolü yerine normal etkileşimli-admin oturum politikasına
   dayanır (yukarıda "Bootstrap ve veritabanı restore" bölümünde belirtilmiştir).

> Not: Manual rate-limit unlock audit boşluğu kapatılmıştır;
> `POST /admin/rate-limits/unlock` artık `LoginRateLimitUnlocked` audit
> event'i yayınlar.

## Hukuki / paketleme

- Jsign, sürüm pinlemesi ve lisans bildirimiyle worker imajında paketlenir.
- Hiçbir vendor PKCS#11 middleware'i **paketlenmez**. Deployment sağlar.
- Microsoft SignTool dahil değildir (Linux-only worker).
- Desteklenen artifact doğrulaması için `osslsigncode` ve .NET SDK dahildir;
  üçüncü taraf bildirimleri imajda korunur.

## İlgili

- [Architecture](architecture.md)
- [Deployment rehberi](deployment-docker-compose.md)
- [Operations rehberi](operations.md)
- [PIN rehberi](pin-file-guide.md)
- [Trust Store rehberi](trust-store-guide.md)
