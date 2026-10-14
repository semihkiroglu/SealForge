# SealForge operasyon rehberi

## Health ve izleme

`GET /health`, her 30 saniyede toplanan snapshot'ı okur; istek başına native kontrol çalıştırmaz. Anonim yanıt `status` ve `checkedAt` içerir; `health:read` scope'lu API anahtarı aynı uçtan bileşen ayrıntısı alabilir. Healthy/Degraded HTTP 200, Unhealthy HTTP 503 döner. Yetkisiz ayrıntı isteği minimal yanıta düşer; rate limit 429 üretebilir. Admin → Health 25 saniyede yenilenir; Refresh yeni snapshot toplar.

```bash
curl https://sealforge.example.com/health
# Özel CA kullanılıyorsa:
curl --cacert /path/to/https-ca.pem https://sealforge.example.com/health
```

Health başarısı signing permission veya fiziksel token E2E kanıtı değildir. Global signing sertifikası yoktur. PIN/API key'i komut argümanı, log veya destek çıktısına eklemeyin. [API kontratı](api.md) bağlayıcıdır.

## Başlangıç

1. PostgreSQL ve migration'ları doğrulayın. `SEALFORGE_UPGRADE_REQUIRED` hatasında veri silmeyin; [yükseltme prosedürünü](signing-permissions-upgrade.md) izleyin.
2. Internal auth secret'ı `sealforge-secret-init` provision eder. Worker genel port açmaz; tam `/health` dışında her yol shared-secret ister.
3. Vendor `.so` dosyasını salt okunur mount ile sağlayın; Admin → Settings → Signing içinde `pkcs11.modules` ve `signing.timestamp_url` değerlerini yönetin. OpenSC discovery varsayılanıdır, signing hedefi değildir.
4. Admin → Tokens → Add Token ile fiziksel kimliği seçin. PIN isteyen veya public sertifika göstermeyen token seçilebilir. Önce browser-encrypted PIN'i provision edin; sonra Verify & Save authenticated tam envanteri kaydeder.
5. Admin → Signing Permissions'ta user/API Client ve kayıtlı sertifikayı dropdown'dan seçin. Aktivasyon fresh MFA ve canlı private-key proof gerektirir. Web/API signing talebi permission'ı açıkça seçmelidir.
6. PIN availability, Jsign, final verifier ve timestamp erişimini doğrulayın. Boş timestamp URL signing'i engeller. Kuyrukta revoke/disable, principal disable/expiry ve token retirement yeniden değerlendirilir.
7. USB kurulumunda pcscd sidecar ve `/run/pcscd/pcscd.comm` erişimini kontrol edin. PIN'siz smoke yalnız discovery/hardening kontrolüdür.

UI runtime ayarlarının tek kaynağı PostgreSQL'dir; token/modül/slot/sertifika/PIN persistence için ENV override yoktur. DB/auth/secret yolları gibi bootstrap değerleri kalır. Plaintext PIN dosyası veya geliştirme fallback'i yoktur.

### CA importer hatası

Trust girdisi reddedilirse `sealforge-worker-ca-init` non-zero çıkar; Worker dependency kapısında kalır. Web/nginx'in çalışması bu sorunu gidermez. Deployment'ın aynı Compose dosya listesini koruyarak:

```bash
docker compose ps --all
docker compose logs sealforge-worker-ca-init
# Trust girdisini düzelttikten sonra:
docker compose up --no-deps sealforge-worker-ca-init
docker compose up -d sealforge-worker-jsign
```

Hotplug yalnız pcscd sidecar'ını restart eder; Worker restart ephemeral PIN key'ini kaybettirir. [PIN yaşam döngüsü](pin-file-guide.md) ve [deployment](deployment-docker-compose.md) rehberlerini kullanın.

## Log ve audit

- `ILogger` → stdout/stderr: satır başına yapılandırılmış JSON; timestamp, level, correlationId, sourceContext, message ve gerektiğinde exception. Uygulama istekleri Information, framework/static/health gürültüsü Debug seviyesindedir.
- `IAuditService` → PostgreSQL `audit_events`: login/MFA, admin mutation, signing, retention, rate limit ve session olayları.
- `IAuditService` → PostgreSQL `access_events`: endpoint, yöntem, HTTP durum, IP, request/client/job/correlation kimlikleri.

Metadata sanitize edilir. Normal loglar API key, parola, setup/recovery/TOTP/LDAP sırrı, PIN, özel anahtar, artifact byte'ları veya tam request body içermez. İlk setup kodu ve açık operator recovery çıktısı normal ILogger/audit'ten ayrı bootstrap istisnalarıdır; destek loglarına eklenmez.

```bash
docker compose logs --follow sealforge-worker-jsign
docker compose logs --follow sealforge-web
```

## Yedek, retention ve güncelleme

Admin → Backup & Restore veya `pg_dump` ile düzenli DB yedeği alın; ayrı geçici DB'de restore ederek doğrulayın. DB yedeği artifact/secret volume'lerini içermez; protector, DataProtection ve gereken Worker key/blob yedeklerini ayrıca koruyun. Uyumsuz eski DB restore'u migration guard'ını geçersiz kılmaz. Canlı volume'lerde `down -v` bakım kısayolu değildir.

Retention/session eşikleri Admin → Settings'ten yönetilir. Debug retention otomatik artifact temizliğini durdurur. Worker source build'i yalnız geliştirme kurulumudur; production güncellemesi korumalı release register, exact image digest ve [image preflight](release-signing.md) gerektirir.

### Admin kurtarma

Yetkili operator, Web DLL'inin bulunduğu ortamda:

```bash
dotnet SealForge.Web.dll recover-admin --user admin@example.com
```

Tek etkin local admin varsa `--user` atlanabilir. Birden fazla admin açık seçim ister. Komut yüksek entropili, tek kullanımlık, 30 dakika geçerli reset kodunu yalnız operator stdout'una yazar; DB'de ASP.NET Core PasswordHasher hash'i tutulur. MFA yeniden kayıt zorunluluğu, kullanılmamış recovery kodlarının temizlenmesi ve security-stamp rotasyonu mevcut session'ları iptal eder; secret'sız audit üretilir. Reset sayfasında yeni parola/MFA oluşturulur.

## Sorun giderme

| Belirti | Kontrol |
|---|---|
| İş Queued kalıyor | Worker, PostgreSQL ve lease durumu |
| Yetki reddi | Açık assignmentId, principal sahipliği/etkinliği, permission revision, token registration |
| Soft-lock / AwaitingAdminApproval | Admin → Tokens; PIN re-entry, fresh MFA, onay ifadesiyle re-enable |
| PIN unavailable | Restart/persistence, yanlış PIN veya zeroization; native login'i otomatik tekrar ettirmeyin |
| Modül/token yok | Mimari, readonly `.so` mount, UI pkcs11.modules, USB sidecar/socket |
| Yabancı job 404 | Owner sınırı; UUID erişim yetkisi değildir |
| İndirme reddi | Client'ın kendi işi, download scope, ReadyForDownload ve retention |

[Fiziksel E2E](physical-token-smoke-test.md), [güvenlik modeli](security-model.md) ve [yükseltme](signing-permissions-upgrade.md) ayrıca doğrulanmalıdır.
