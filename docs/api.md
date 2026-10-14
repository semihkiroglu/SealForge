# SealForge API referansı

## Genel bakış

SealForge; imzalama işi göndermek, iş durumunu sorgulamak, imzalı artifact
indirmek ve sistemi yönetmek için bir REST API sunar.

**Base URL**: `https://your-sealforge-host/api/v1`
**Swagger UI**: Development modda çalışırken `/swagger` altında kullanılabilir.

## Kimlik doğrulama

### API anahtarı (Bearer token)

Tüm `/api/v1/*` istekleri, `Authorization` başlığında Bearer şemasıyla
gönderilen bir API anahtarı gerektirir:

```http
Authorization: Bearer ***
```

API anahtarları Admin UI'dan yönetilir ve hash'lenmiş değerleriyle doğrulanır.
`X-Api-Key` başlık desteği, fallback'i veya eski uyumluluk yolu **yoktur**.
Geçerli bir Bearer token olmadan gelen istekler `401 Unauthorized` alır.

**Önemli**: API anahtarı kullanıcı parolası değildir. API anahtarları otomatik
CI/CD istemcileri için tasarlanmış uzun ömürlü kimlik bilgileridir. Kullanıcı
parolaları yalnız etkileşimli Admin UI login'inde kullanılır; bu login ayrıca
TOTP MFA gerektirir.

### Etkileşimli oturum (cookie)

Admin uçları, Blazor Admin UI login akışıyla kurulan cookie tabanlı kimlik
doğrulamayı kullanır. Bu uçlar MFA'lı etkin bir etkileşimli oturum ve `Admin`
rolü gerektirir.

## API akışı

```
GET  /api/v1/signing-permissions    → Kendi kullanılabilir permission'larınızı listeleyin
POST /api/v1/signing-jobs           → Artifact'ı imzaya gönderin
GET  /api/v1/signing-jobs/{jobId}   → İş durumunu sorgulayın
GET  /api/v1/signing-jobs/{jobId}/download → İmzalı artifact'ı indirin
```

**Eşzamanlı (synchronous) uç yoktur.** İstemciler gönderimden sonra durumu
yoklamak zorundadır.

## İş durumları

| Durum | Açıklama |
|--------|-------------|
| `Created` | İş alındı, henüz kuyruğa girmedi |
| `Queued` | İş işleme kuyruğuna eklendi |
| `AwaitingAdminApproval` | Worker işi bekletiyor: PIN mevcut değil (re-entry/kurulum gerekli) veya token erişimi başarısız olup PIN sıfırlandı. Admin müdahalesi gerekir |
| `Processing` | Worker işi aldı |
| `ReadyForDownload` | İmzalama, timestamp ve doğrulama başarılı |
| `Failed` | İmzalama, timestamp veya doğrulama başarısız |
| `Cancelled` | İş admin tarafından iptal edildi |
| `Expired` | Çıktı TTL'i indirmeden önce doldu |
| `BlockedByTokenState` | Token soft-lock'ta; admin incelemesi gerekir |

## Signing permission listesi

`GET /api/v1/signing-permissions`, API Client'ın **kendi** kullanılabilir
izinlerini listeler. Yalnız etkin permission'lar ve yetkilendirmeyi geçenler
döner; başka bir principal'ın izinleri asla dönmez. Bu uç `submit` scope'u
gerektirir.

```http
GET /api/v1/signing-permissions
Authorization: Bearer ***
```

**curl**:

```bash
curl -s https://sealforge.example.com/api/v1/signing-permissions \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}" | jq .
```

**Yanıt** `200 OK`:

```json
[
  {
    "assignmentId": "b7c1e0f2-9a34-4c1d-8e56-1f0a2b3c4d5e",
    "name": "release-signing",
    "certificateLabel": "Example EV Code Signing Token",
    "certificateThumbprint": "0123456789ABCDEF0123456789ABCDEF01234567"
  }
]
```

`assignmentId`, imzalama gönderiminde `artifact` yanında açıkça seçilmesi
zorunlu permission ID'sidir. Uygun izin yoksa boş dizi (`[]`) döner.

## İmzalama işi gönderme

Artifact'ı multipart form ile imzaya gönderir.

**Önemli**: `artifactType` istemci tarafından gönderilen bir alan **değildir**.
Sunucu, artifact tipini dosya uzantısından ve içerik yapısından algılar ve
doğrular. Desteklenen tipler `.exe`, `.dll`, `.msi` ve `.nupkg`'dur.
Desteklenmeyen uzantılar `415 Unsupported Artifact Type` döner. Uzantı/içerik
uyuşmazlıkları (örn. PE içeriği taşıyan `.msi`) `400 Invalid Artifact` döner.

**Önemli**: `assignmentId` zorunludur; tam olarak bir kez gönderilmeli ve
kanonik bir UUID olmalıdır. Bu değer, Signing Permissions ekranındaki veya
`GET /api/v1/signing-permissions` yanıtındaki permission ID'sidir. Eksik,
boş, birden çok veya parse edilemeyen değer
`400 Bad Request` ile `{"error":"An explicit assignmentId is required."}`
döner. Permission yetkili değilse (pasif, süresi dolmuş, revoke edilmiş,
uygunsuz sertifika vb.) istek `403 Forbidden` ile reddedilir. Permission,
yükleme bitiminde yeniden doğrulanır; bu sırada değişmişse (revision farkı)
istek yine `403 Forbidden` döner.

```http
POST /api/v1/signing-jobs
Content-Type: multipart/form-data

--boundary
Content-Disposition: form-data; name="artifact"; filename="my-app.exe"
Content-Type: application/octet-stream

[binary data]
--boundary
Content-Disposition: form-data; name="assignmentId"
Content-Type: text/plain

b7c1e0f2-9a34-4c1d-8e56-1f0a2b3c4d5e
--boundary
Content-Disposition: form-data; name="clientCorrelationId"
Content-Type: text/plain

build-123
--boundary--
```

**curl**:

```bash
curl -X POST https://sealforge.example.com/api/v1/signing-jobs \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}" \
  -F "artifact=@my-app.exe" \
  -F "assignmentId=b7c1e0f2-9a34-4c1d-8e56-1f0a2b3c4d5e" \
  -F "clientCorrelationId=build-123"
```

**PowerShell**:

```powershell
$headers = @{
    Authorization = "Bearer $env:SEALFORGE_API_KEY"
}
$form = @{
    artifact = Get-Item -Path ".\my-app.exe"
    assignmentId = "b7c1e0f2-9a34-4c1d-8e56-1f0a2b3c4d5e"
    clientCorrelationId = "build-123"
}
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs" `
  -Method Post `
  -Headers $headers `
  -Form $form
```

**Yanıt** `201 Created`:

```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "Created",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": null,
  "failureReason": null,
  "errorCode": null
}
```

## İş durumu sorgulama

```http
GET /api/v1/signing-jobs/{jobId}
```

`jobId` bir GUID'dir (örn. `a1b2c3d4-e5f6-7890-abcd-ef1234567890`). Bu uç
`status` scope'u gerektirir.

**Sahiplik:** Yalnız işi gönderen API Client durumu sorgulayabilir. Başka bir
API Client'ın işi için (ve hiç var olmayan bir job kimliği için) yanıt
`404 Not Found` olur; job'ın varlığı sızdırılmaz. API Client işlerinde sahiplik
eşleşmesi `ApiClientId` üzerindendir ve etkileşimli kullanıcı işleri
(`UserId` dolu olanlar) API üzerinden sorgulanamaz.

**curl**:

```bash
curl -s https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890 \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}" | jq .
```

**PowerShell**:

```powershell
$headers = @{ Authorization = "Bearer $env:SEALFORGE_API_KEY" }
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890" `
  -Headers $headers
```

**Yanıt** `200 OK`:

```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "Queued",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": null,
  "failureReason": null,
  "errorCode": null
}
```

**`ReadyForDownload` yanıtı**:

```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "ReadyForDownload",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": "2026-06-15T10:30:45Z",
  "failureReason": null,
  "errorCode": null
}
```

**`Failed` yanıtı**:

```json
{
  "jobId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "Failed",
  "fileName": "my-app.exe",
  "artifactType": "Exe",
  "clientCorrelationId": "build-123",
  "createdAt": "2026-06-15T10:30:00Z",
  "completedAt": "2026-06-15T10:30:10Z",
  "failureReason": "Verification failed: signature does not match",
  "errorCode": "VERIFY_FAILED"
}
```

`failureReason` kısa bir mesajdır; `errorCode` kararlı, makine tarafından
okunabilir bir sınıflandırmadır (örn. `SIGNING_PERMISSION_DENIED`,
`SIGNING_TARGET_MISMATCH`, `SIGNING_CONFIGURATION_INVALID`). Ayrıntılı hata
metni (`FailureDetail`) yalnız admin tarafında görülür, public yanıta konmaz.

**Yanıt** `404 Not Found`:

```json
{
  "error": "Signing job not found."
}
```

## İmzalı artifact indirme

Yalnızca durum `ReadyForDownload` iken kullanılabilir. Diğer durumlar
`403 Forbidden` (boş gövde) döner. Bu uç `download` scope'u gerektirir.

```http
GET /api/v1/signing-jobs/{jobId}/download
```

**Sahiplik:** Durum sorgusundaki gibi; başka bir API Client'ın işi veya
olmayan bir job `404 Not Found` döner. `ReadyForDownload` dışındaki durumlar
(yüklenmiş API Client'ın kendi işi olsa bile) `403 Forbidden` döner.

**curl**:

```bash
curl -o my-app-signed.exe \
  https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890/download \
  -H "Authorization: Bearer ${SEALFORGE_API_KEY}"
```

**PowerShell**:

```powershell
$headers = @{ Authorization = "Bearer $env:SEALFORGE_API_KEY" }
Invoke-RestMethod -Uri "https://sealforge.example.com/api/v1/signing-jobs/a1b2c3d4-e5f6-7890-abcd-ef1234567890/download" `
  -Headers $headers `
  -OutFile "my-app-signed.exe"
```

**Yanıt** `200 OK`, `application/octet-stream` ikili içerik.

**Yanıt** `403 Forbidden` — durum `ReadyForDownload` değilken; boş gövde
döner (ASP.NET Core varsayılan Forbid sonucu).

**Yanıt** `404 Not Found` — job yoksa veya çıktı artifact'ı hazır değilse
(`{"error":"Artifact not available."}`).

## Health ucu

Health check ucu, **30 saniyede bir çalışan arka plan health toplama
servisinin** son anlık görüntüsünü döner. İstek başına canlı health check
**çalıştırmaz**; snapshot bayatlığı en fazla ~30 saniyedir.

Uç, kimlik doğrulamaya göre iki modda çalışır. `401 Unauthorized` veya
`403 Forbidden` **dönmez** — kimliksiz çağıranlar her zaman geçerli bir yanıt
alır.

### Amaç

- **Docker / orkestratör liveness probe'ları** — kimlik doğrulamasız çağırın;
  `checkedAt` içeren minimal durum kontrolü alırsınız.
- **Operasyonel panolar** — `health:read` scope'una sahip bir API anahtarıyla
  çağırın; `checkedAt` ile tam bileşen düzeyinde döküm alırsınız.

### İstek

```http
GET /health
```

### Mod 1 — Anonim / kimliksiz (minimal)

Kimlik doğrulama gerekmez. `status` ve `checkedAt` (arka plan servisinin bu
veriyi topladığı ISO 8601 UTC zaman damgası) döner. Cookie tabanlı etkileşimli
oturumlar da (login olmuş admin tarayıcısı) minimal yanıtı alır — uç yalnız
`Authorization` başlığını inceler.

**curl**:

```bash
curl https://sealforge.example.com/health
```

**Yanıt** `200 OK`:

```json
{"status":"Healthy","checkedAt":"2026-06-15T10:30:00.0000000+00:00"}
```

`status` olası değerleri `Healthy`, `Degraded` ve `Unhealthy`'dir. `checkedAt`
değeri en son arka plan health toplamasının UTC zaman damgasıdır (en fazla
~30 saniye eski).

### Mod 2 — Kimlikli (ayrıntılı)

İstek geçerli bir `Authorization: Bearer ***` başlığı içeriyorsa ve anahtar
`health:read` scope'una sahipse, uç `checkedAt` ile tam bileşen dökümünü döner.

**curl**:

```bash
curl -H "Authorization: Bearer ***" https://sealforge.example.com/health
```

**Yanıt** `200 OK`:

```json
{
  "status": "Healthy",
  "duration": 15.345,
  "components": [
    {
      "name": "disk-space",
      "status": "Healthy",
      "duration": 0.105,
      "description": "Sufficient space available on artifact disk.",
      "data": {
        "thresholdPercentage": 90.0,
        "volumes": {
          "artifactStorage": {
            "path": "/var/lib/sealforge/artifacts",
            "totalBytes": 107374182400,
            "availableBytes": 64424509440,
            "usedPercentage": 40.0
          }
        }
      }
    },
    {
      "name": "postgres",
      "status": "Healthy",
      "duration": 8.2,
      "description": "PostgreSQL connection is healthy.",
      "data": {
        "provider": "Npgsql",
        "pgdataVolume": {
          "path": "/var/lib/postgresql/data",
          "totalBytes": 53687091200,
          "availableBytes": 34913288192,
          "usedPercentage": 35.0
        }
      }
    },
    {
      "name": "tls_certificate",
      "status": "Healthy",
      "duration": 0.001,
      "description": "TLS certificate is healthy.",
      "data": {
        "observed": true,
        "fingerprintChanged": false,
        "expiryWarning": false,
        "notAfter": "2027-03-15T12:00:00Z",
        "mode": "Production"
      }
    },
    {
      "name": "token-health",
      "status": "Healthy",
      "duration": 250.0,
      "description": "All token health checks passed.",
      "data": {
        "workerStatusApiUrl": "http://sealforge-worker-jsign:8081/",
        "tokenStatus": "Detected",
        "moduleConfigured": true,
        "moduleAvailable": true,
        "configurationComplete": true,
        "tokenDetected": true,
        "tokenLabel": "Example EV Code Signing Token",
        "tokenSerialNumber": "0123456789ABCDEF",
        "pinConfigured": true,
        "toolsReady": true,
        "timestampReachable": true,
        "timestampUrl": "https://timestamp.digicert.com",
        "pkcs11Module": { "state": "Loaded", "failureCode": "", "reason": "" },
        "token": { "state": "TokenPresent", "label": "Example EV Code Signing Token", "serialNumber": "0123456789ABCDEF", "reason": "" },
        "signingReadiness": { "state": "Ready", "reasonCode": "", "reason": "" },
        "checkedAtUtc": "2026-06-15T10:29:59.0000000+00:00",
        "lockedInstanceCount": 0,
        "jsignAvailable": true,
        "verificationAvailable": true
      }
    },
    {
      "name": "worker",
      "status": "Healthy",
      "duration": 15.0,
      "description": "Worker is running with active leases.",
      "data": {
        "activeLeases": 1,
        "staleLeases": 0,
        "lastHeartbeat": "2026-06-15T10:29:55.0000000+00:00"
      }
    }
  ],
  "checkedAt": "2026-06-15T10:30:00.0000000+00:00"
}
```

#### Alanlar (ayrıntılı yanıt — yalnız Mod 2)

Aşağıdaki tablodaki tüm alanlar **yalnız** kimlikli (Mod 2) yanıtlarda döner.
Anonim (Mod 1) yanıt yalnız `status` ve `checkedAt` içerir.

| Alan | Tip | Açıklama |
|-------|------|-------------|
| `status` | string | Toplu durum: `Healthy`, `Degraded` veya `Unhealthy` |
| `duration` | number | Toplam kontrol süresi (milisaniye) |
| `components` | array | Bileşen başına health kayıtları |
| `components[].name` | string | Bileşen anahtarı (`disk-space`, `postgres`, `tls_certificate`, `token-health`, `worker`) |
| `components[].status` | string | Bileşen durumu: `Healthy`, `Degraded` veya `Unhealthy` |
| `components[].duration` | number | Bileşen kontrol süresi (milisaniye) |
| `components[].description` | string | İnsan okunur bileşen health açıklaması |
| `components[].data` | object | Bileşene ve yapılandırmaya göre değişen veri sözlüğü |
| `components[].data.volumes` | object | **disk-space** — volume adı → volume bilgisi eşlemesi (path, totalBytes, availableBytes, usedPercentage) |
| `components[].data.thresholdPercentage` | number | **disk-space** — Degraded durumunu tetikleyen kullanım yüzdesi |
| `components[].data.provider` | string | **postgres** — bağlantı provider'ı (`"Npgsql"`) |
| `components[].data.pgdataVolume` | object | **postgres** — yalnız `HealthChecks__PgDataPath` yapılandırılmışsa bulunur. Alanlar: `path`, `totalBytes`, `availableBytes`, `usedPercentage`. Yapılandırılmadığında postgres `data` nesnesi yalnız `provider` içerir |
| `components[].data.observed` | bool | **tls_certificate** — TLS metadata'sı güvenilen bir proxy isteğiyle gözlenmiş mi |
| `components[].data.fingerprintChanged` | bool | **tls_certificate** — TLS sertifika fingerprint'i değiştiyse true |
| `components[].data.expiryWarning` | bool | **tls_certificate** — sertifika 30 gün içinde dolacaksa true |
| `components[].data.notAfter` | string | **tls_certificate** — sertifika bitiş tarihi (ISO 8601) |
| `components[].data.mode` | string | **tls_certificate** — TLS çalışma modu |
| `components[].data.tokenStatus` | string | **token-health** — donanım token durumu (`Detected`, `NotDetected`, `NotConfigured`, `Unavailable`) |
| `components[].data.moduleConfigured` | bool | **token-health** — PKCS#11 modül yolu yapılandırılmış mı |
| `components[].data.moduleAvailable` | bool | **token-health** — PKCS#11 modülü diskte erişilebilir mi |
| `components[].data.configurationComplete` | bool | **token-health** — gerekli token yapılandırmasının tamamı mevcut mu |
| `components[].data.tokenDetected` | bool | **token-health** — donanım token'ı algılandı mı |
| `components[].data.tokenLabel` | string | **token-health** — insan okunur token label'ı |
| `components[].data.tokenSerialNumber` | string | **token-health** — token seri numarası |
| `components[].data.pinConfigured` | bool | **token-health** — token PIN'i yapılandırılmış mı |
| `components[].data.toolsReady` | bool | **token-health** — imzalama ve doğrulama araçları hazır mı |
| `components[].data.timestampReachable` | bool | **token-health** — timestamp authority erişilebilir mi |
| `components[].data.timestampUrl` | string | **token-health** — yapılandırılmış timestamp authority URL'i |
| `components[].data.pkcs11ModulePath` | string | **token-health** — kayıtlı token'ın PKCS#11 modül yolu (boş olabilir) |
| `components[].data.checkedAtUtc` | string | **token-health** — Worker'ın token durumunu topladığı ISO 8601 UTC zaman damgası; üst düzey `checkedAt` ise Web health snapshot zamanıdır |
| `components[].data.lockedInstanceCount` | number | **token-health** — kilitli anahtar erişim örneği sayısı |
| `components[].data.jsignAvailable` | bool | **token-health** — Jsign aracı mevcut mu |
| `components[].data.verificationAvailable` | bool | **token-health** — doğrulama aracı mevcut mu |
| `components[].data.activeLeases` | number | **worker** — etkin lease'li imzalama işi sayısı |
| `components[].data.staleLeases` | number | **worker** — süresi geçmiş lease sayısı (yanıt vermeyen worker işareti) |
| `components[].data.lastHeartbeat` | string | **worker** — en son worker lease zamanı (ISO 8601; lease yoksa boş string) |
| `checkedAt` | string | Arka plan servisinin bu snapshot'ı topladığı ISO 8601 UTC zaman damgası (en fazla ~30 saniye eski) |

Bazı bileşenler ek veri sağlar ve bu sözlük bileşen/yapılandırmaya göre
değişir (örn. `pkcs11Module`, `loadedLibraries`, `pcscDiagnostic`, `token`,
`signingReadiness`, `lockedInstances`).

### HTTP durum semantiği

HTTP durum kodu, özel ResponseWriter çalışmadan **önce** ASP.NET Core'un
varsayılan health-check middleware'i tarafından ayarlanır:

- `200 OK` — toplu durum `Healthy` veya `Degraded`
- `503 Service Unavailable` — toplu durum `Unhealthy`

`Degraded` bir bileşen HTTP durumunu değiştirmez — uç yine `200` döner.

### Arka plan toplama

Health verisi, bir arka plan servisi (`HealthSnapshotService`) tarafından her
**30 saniyede** toplanır ve bellekte önbelleğe alınır. `/health` ve Admin
Health sayfasına yapılan tüm istekler bu önbellekten okur. Admin Health
sayfasındaki manuel **Refresh**, hemen yeni bir kontrol ve önbellek güncellemesi
zorlar.

### Hata yanıtları

Rate limit'e takılan API anahtarları `429 Too Many Requests` ve
`{"error":"Rate limit exceeded"}` alır. Başka hata yanıtı dönmez — uç hiçbir
zaman `401` veya `403` üretmez.

Yanıt ayrıca `Cache-Control: no-store` içerir.

### Veritabanı kapalıyken davranış

PostgreSQL erişilemezse toplu health durumu `Unhealthy` olur ve uç HTTP
`503 Service Unavailable` döner. `/health` ucunun kendisi erişilebilir kalır —
etkileşimli UI yollarına uygulanan `DatabaseUnavailableMiddleware`
yönlendirmesinden muaftır.

`/api/*` uçlarını çağıran API istemcileri `/database-unavailable`'a
**yönlendirilmez**. Veritabanı kapalıyken API uçları kendi yapılandırılmış
hata yanıtlarını döner (örn. restore ucu `503 Service Unavailable` ve
`{"error":"..."}` döner).

Veritabanı erişilemez hale geldiğinde veya toparlandığında, health ucunun
arka plan snapshot servisi bir sonraki toplama döngüsüne kadar (en fazla 30
saniye) bayat veri dönebilir. Toparlanma sonrası snapshot otomatik güncellenir.

## Admin uçları

Admin uçları MFA'lı etkileşimli oturum ve `Admin` rolü gerektirir. `/api/v1`
grubunun parçası değildir ve API key kimlik doğrulaması kullanmaz.

Aşağıdakiler **Blazor Server sayfalarıdır** (JSON API değil, HTML UI):

| Sayfa | Rota | Amaç |
|------|-------|---------|
| Admin Tokens | `/admin/tokens` | Token envanteri + Add Token wizard'ı: Scan & Select → PIN → Verify & Save (token'lar wizard açıkken otomatik görünür; manuel Detect adımı yok); tarayıcı-şifreli PIN girişi, `token.pin_persist` anahtarı, soft-lock sonrası MFA'lı key re-enable ve tam sertifika envanteri (varsayılan sertifika seçilmez) |
| Admin Settings | `/admin/settings` | PostgreSQL tabanlı runtime yapılandırması: retention/session eşikleri ve önerilen varsayılanlar, RFC 3161 timestamp URL'i (`signing.timestamp_url`) ve ek PKCS#11 modülleri (`pkcs11.modules`) |
| Signing Permissions | `/admin/signing-permissions` | Kayıtlı sertifikayı bir kullanıcıya veya API Client'a yetkilendirme (dropdown'dan seçim; fresh-MFA admin) |
| Health | `/admin/health` | Health snapshot + güvenlik uyarıları (25 sn arka plan yenilemesi) |
| Users / API Clients / Jobs / Audit / LDAP Realms / Backup / Rate Limits | `/admin/*` | Standart yönetim sayfaları |

### Audit log dışa aktarma

```http
GET /admin/audit/export?startDate=...&endDate=...&format=...&eventType=...&outcome=...&limit=...&offset=...
```

Sorgu parametreleri:

| Parametre | Gerekli | Açıklama |
|-----------|----------|-------------|
| `startDate` | Hayır | Başlangıç tarihi (ISO 8601). Eski `from` da kabul edilir. |
| `endDate` | Hayır | Bitiş tarihi (ISO 8601). Eski `to` da kabul edilir. |
| `format` | Hayır | Çıktı formatı: `json` (varsayılan) veya `csv` |
| `eventType` | Hayır | Event tipine göre filtre |
| `outcome` | Hayır | Outcome'a göre filtre |
| `limit` | Hayır | Dönecek maksimum kayıt (sunucu tarafından sınırlanır) |
| `offset` | Hayır | Sayfalama için kayıt offset'i |

### PostgreSQL yedek indirme

```http
GET /admin/backup/download
```

Geçici bir PostgreSQL custom-format dump oluşturur ve doğrudan admin
tarayıcısına akıtır. `200 OK` ve `application/octet-stream` içerik döner.

Olası hata yanıtları: `504 Gateway Timeout` (yedek zaman aşımı),
`503 Service Unavailable` (yedek başarısız).

### PostgreSQL restore

```http
POST /admin/restore
Content-Type: multipart/form-data
```

Restore için PostgreSQL custom-format `.dump` dosyası yükleyin. Restore
sırasında uygulama maintenance moduna girer.

Olası yanıtlar: `200 OK` (başarılı), `400 Bad Request` (geçersiz dosya),
`409 Conflict` (zaten süren bir maintenance işlemi), `413 Payload Too Large`
(dosya maksimum restore boyutunu aşıyor), `422 Unprocessable Entity` (restore
başarısız), `504 Gateway Timeout` (restore zaman aşımı).

### Rate limit listesi

```http
GET /admin/rate-limits
```

Kilitli tüm IP ve kullanıcı adlarını, kilit expiry'si ve hata sayılarıyla
listeler.

### Rate limit kaldırma

```http
POST /admin/rate-limits/unlock
Content-Type: application/json

{
  "type": "ip",
  "value": "192.168.1.100"
}
```

Kilitli bir IP veya kullanıcı adını manuel olarak açar. Bu işlem
`LoginRateLimitUnlocked` audit event'i olarak kaydedilir.

## İlk kurulum restore

İlk kurulum sırasında (ilk admin yapılandırılmadan önce), bir PostgreSQL
yedeğini geri yüklemek için public bir uç kullanılabilir. API key kimlik
doğrulaması gerekmez; ancak bu yıkıcı işlem için **tek kullanımlık setup
kodu** zorunludur: `X-Setup-Code` başlığı eksik veya geçersizse `401
Unauthorized` (`SetupCodeMissing`/`SetupCodeInvalid`) döner. Setup kodu
ilk başarılı doğrulamada tüketilir; `SetupCodeExpired` `409 Conflict`,
`SetupCodeRateLimited` `429 Too Many Requests` döner.

```http
POST /api/setup/restore
Content-Type: multipart/form-data
X-Setup-Code: <one-time setup code>
```

Form alanı: `file` veya `backup` (`.dump` restore dosyası).

Başarıda `200 OK`; geçersiz dosyada `400 Bad Request`; kurulum zaten
tamamlanmışsa veya bir restore sürüyorsa `409 Conflict`; veritabanı
erişilemezse `503 Service Unavailable`; restore timeout aşıyorsa
`504 Gateway Timeout` döner.

## Hata yanıtları

| HTTP durumu | Anlamı |
|-------------|---------|
| `400 Bad Request` | Eksik/geçersiz alanlar, `assignmentId` eksik veya uzantı/içerik uyuşmazlığı |
| `401 Unauthorized` | API key yok/geçersiz; setup kodunda eksik/geçersiz `X-Setup-Code` |
| `403 Forbidden` | Signing permission reddedildi, artifact indirmeye hazır değil veya erişim reddedildi |
| `404 Not Found` | Job ID yok, job sahibi başka bir API Client veya çıktı artifact'ı hazır değil |
| `409 Conflict` | İş durumu çatışması (örn. zaten tamamlanmış) veya setup kodu süresi dolmuş |
| `413 Payload Too Large` | Artifact yapılandırılan maksimum upload boyutunu aşıyor (`SEALFORGE_MAX_UPLOAD_SIZE`, varsayılan 1024 MiB) |
| `415 Unsupported Artifact Type` | Dosya uzantısı desteklenmiyor (yalnız .exe, .dll, .msi, .nupkg) |
| `429 Too Many Requests` | Rate limit aşıldı |
| `500 Internal Server Error` | Beklenmeyen sunucu hatası |
| `503 Service Unavailable` | TLS fingerprint blocker aktif veya geçici servis sorunu |
| `507 Insufficient Storage` | Depolama volume'ü bu artifact'ı işlemek için yeterli kapasiteye sahip değil |

İndirme ucundaki `403 Forbidden` dışında tüm hata yanıtları tutarlı JSON
biçimini izler:

```json
{
  "error": "Human-readable error message"
}
```

## Genel CI entegrasyon örneği

```yaml
# Generic CI pipeline adımı — kendi CI sisteminize uyarlayın
steps:
  - name: Submit signing job
    run: |
      RESPONSE=$(curl -X POST "${SEALFORGE_URL}/api/v1/signing-jobs" \
        -H "Authorization: Bearer ${SEALFORGE_API_KEY}" \
        -F "artifact=@${ARTIFACT_PATH}" \
        -F "assignmentId=${SEALFORGE_ASSIGNMENT_ID}" \
        -F "clientCorrelationId=${CI_PIPELINE_ID}")
      JOB_ID=$(echo "$RESPONSE" | jq -r '.jobId')

  - name: Wait for signing
    run: |
      # ReadyForDownload veya Failed olana kadar yokla
      while true; do
        STATUS=$(curl -s "${SEALFORGE_URL}/api/v1/signing-jobs/${JOB_ID}" \
          -H "Authorization: Bearer ${SEALFORGE_API_KEY}" | jq -r '.status')
        case "$STATUS" in
          ReadyForDownload) break ;;
          Failed) exit 1 ;;
          AwaitingAdminApproval) echo "Admin müdahalesi gerekli (PIN)"; exit 1 ;;
          BlockedByTokenState) echo "Token soft-lock; admin incelemesi gerekli"; exit 1 ;;
          *) sleep 5 ;;
        esac
      done

  - name: Download signed artifact
    run: |
      curl -o "${ARTIFACT_PATH}.signed" \
        "${SEALFORGE_URL}/api/v1/signing-jobs/${JOB_ID}/download" \
        -H "Authorization: Bearer ${SEALFORGE_API_KEY}"
```

> **Not**: Yukarıdaki örnek generic'tir. Jenkins, GitLab CI, TeamCity ve diğer
> sistemlerin değişken, sır ve koşul sözdizimi farklıdır; kendi CI
> sisteminizin dokümantasyonuna göre uyarlayın. `SEALFORGE_ASSIGNMENT_ID`
> değeri, API Client'a yetkilendirilmiş permission ID'sidir
> (`GET /api/v1/signing-permissions`).

## Yoklama (polling) ve geri çekilme rehberi

SealForge eşzamanlı bir submit-and-poll ucu **sunmadığı** için istemciler iş
tamamlanmasını **yoklamak** zorundadır. Sunucu yükünü azaltmak ve geçici
hataları yönetmek için şu kurallara uyun.

### Önerilen yoklama aralığı

| İş yaşı | Yoklama aralığı | Gerekçe |
|---------|--------------|-----------|
| 0–30 saniye | Her 5 saniye | Tipik imzalama işleri hızlı tamamlanır |
| 30–120 saniye | Her 10 saniye | Uzun süren işleme (büyük artifact'lar, yavaş token'lar) |
| > 120 saniye | Her 20 saniye | V1 için olası değil; gereksiz yükten kaçının |

### HTTP hatalarında exponential backoff

Bir yoklama 2xx dışı durum dönerse (ağ hatası, 429 Too Many Requests,
503 Service Unavailable), exponential backoff uygulayın:

```
2 sn bekle → 4 sn → 8 sn → 16 sn → en fazla 30 sn
```

5 ardışık hatadan sonra işi başarısız sayın ve operasyonu uyarın.

### Idempotency

Tüm durum sorguları idempotenttir ve güvenle tekrarlanabilir. Sonraki tüm
yoklamalarda gönderimde dönen `jobId` değerini kullanın.

### Timeout

Bir iş **30 dakika** içinde terminal duruma ulaşmazsa (`ReadyForDownload`,
`Failed`, `Cancelled`, `Expired`, `BlockedByTokenState`) takılmış kabul edin
ve operasyonla iletişime geçin.

### Yoklamayı durdurulacak terminal durumlar

Şu durumlardan birinde yoklamayı durdurun:

- `ReadyForDownload` — indirmeye geçin
- `Failed` — `failureReason` ve `errorCode` inceleyin; yeni bir iş göndererek
  yeniden deneyin
- `Cancelled` — iş admin tarafından iptal edildi
- `Expired` — çıktı TTL'i indirmeden önce doldu
- `BlockedByTokenState` — token soft-lock'ta; admin ile iletişime geçin
- `AwaitingAdminApproval` — PIN kurulumu/re-entry gerekiyor; admin ile
  iletişime geçin
