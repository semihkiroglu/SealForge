# SealForge mimarisi

## Sistem

SealForge katmanlı bir .NET uygulamasıdır. Public giriş Nginx'tir. Web kimlik doğrulama, UI ve API'yi; Worker PKCS#11 erişimi, imzalama, timestamp ve doğrulamayı yürütür. İki servis PostgreSQL ve artifact volume'unu paylaşır. Token PIN'i ve özel signing key Web'e verilmez.

```text
Browser / API Client → Nginx HTTPS → Web
                                     ├─ PostgreSQL: envanter, permissions, jobs, audit, runtime ayarları
                                     ├─ Paylaşılan artifact volume: upload / owner download
                                     └─ Internal authenticated Worker API
                                              ├─ Encrypted PIN store → RAM lease
                                              └─ PKCS#11 → Jsign → TSA → signature verification
```

## Bileşenler

| Bileşen | Sorumluluk | Erişim sınırı |
|---|---|---|
| `nginx` | HTTPS ve Web routing | Token/modül/PIN/Jsign erişimi yok |
| `sealforge-web` | Blazor UI, REST API, auth, upload, sahiplik kontrollü durum/indirme, retention | PostgreSQL, Web-only koruma anahtarları ve public TLS metadata; token özel anahtarına erişim yok |
| `sealforge-worker-jsign` | Tek leased job, PKCS#11 key proof, Jsign, timestamp, verification | Worker-only modül/PIN/trust mount'ları; public port yok |
| `sealforge-worker-ca-init` | Root-only one-shot CA import | Network yok; yalnız trust volume'u |
| `sealforge-secret-init` | Internal API secret ve SecretProtector key ilk provisioning'i | Network yok; mevcut secret'ı sessiz değiştirmez |
| `sealforge-pcscd` | Fiziksel USB token'ın PC/SC resource manager'ı | USB profili; yalnız USB/CCID, PIN/modül/artifact erişimi yok |
| `postgres` | Kalıcı uygulama durumu | Plaintext PIN, signing private key veya artifact bytes saklamaz |

Worker, .NET 10 SDK, Java 17 ve pinlenmiş Jsign 7.5 kullanır. NUPKG doğrulaması SDK'nın `dotnet nuget verify --all` komutuyla yapılır. EXE/DLL/MSI için pinlenmiş osslsigncode, signer ve TSA chain'ini doğrular.

## Kalıcı model

- `registered_tokens`: fiziksel kaydın modül, slot, seri ve üretici kimliği. V1'de tek enabled token.
- `token_certificates`: token'daki tam public X.509 envanteri; gerçek DER, SHA-1 thumbprint, SHA-256 fingerprint ve CKA_ID. Varsayılan sertifika yoktur.
- `signing_permissions`: tam bir kullanıcı veya API Client'a tek envanter sertifikasını kullanma yetkisi. Farklı principal'lar aynı sertifikaya yetkilendirilebilir.
- `signing_jobs`: owner ile immutable permission revision/token/certificate snapshot'ı. API job'ı `ApiClientId`, Web job'ı `UserId` taşır.
- `key_access_states`: kayıtlı fiziksel token başına PIN/key failure soft-lock durumu.
- `runtime_configuration`: UI-managed ayarlar; Worker bunları PostgreSQL'den okur.

Sertifika geçerliliği, code-signing EKU/key usage ve native private-key eşleşmesi imzalama yetkisi verilmeden/yürütülmeden doğrulanır. Token login tek başına private-key eşleşmesinin kanıtı değildir; Worker taze challenge imzasını sertifikanın public key'iyle doğrular.

## İş akışı

1. Web kullanıcısı veya API Client kendisine verilmiş permission'ı açıkça seçer. API multipart isteği `assignmentId` içerir; scope veya Admin rolü tek başına certificate-use yetkisi vermez.
2. Web upload içeriğini doğrular, permission'ı yeniden yetkilendirir, snapshot ve owner'ı job'a bağlar ve enqueue eder.
3. Worker bir job lease'i alır. Permission, principal, token ve sertifika kimliği private-key erişiminden önce yeniden doğrulanır. Revoke/disable/revision değişimi veya DB erişim hatası fail-closed'dur.
4. Native slot/seri/üretici/DER hash/CKA_ID/alias/private-key proof tam hedefle eşleşmelidir. Global thumbprint, ilk sertifika veya default slot fallback'i yoktur.
5. Jsign tam hedefle imzalar. Timestamp zorunludur. Final verification ayrıca gerçek signer'ın SHA-256 fingerprint'ini permission hedefiyle sınırlar; yalnız process exit 0 yeterli değildir.
6. Yalnız sign + timestamp + verification başarılıysa job `ReadyForDownload` olur. Hatalı/blocked işler indirilebilir değildir.
7. Status ve download principal sahipliğini korur. UUID bilmek erişim sağlamaz; imzalama permission revoke'u geçmişte tamamlanmış bir artifact'ın ownership'ini değiştirmez.

V1 concurrency 1 ve job lease süresi beş dakikadır. Certificate/permission sayısı bu sınırın parçası değildir. Token/certificate kalıcı kimlikleri V2 çoklu token modelinin temelidir; V2 runtime dağıtımı V1'in parçası değildir.

## PIN ve yapılandırma

PIN provisioning yalnız browser WebCrypto → Worker public key → encrypted envelope → kısa ömürlü RAM lease yoludur. Plaintext PIN ENV, legacy PIN file veya DB akışı yoktur. Native erişim hatası PIN'i zeroize eder ve fresh MFA ile açık administrator recovery gerektirir; polling otomatik PIN denemesi yapmaz.

UI'dan yönetilen modül/slot, certificate permissions, PIN persistence, timestamp ve runtime ayarlarının ENV karşılığı yoktur. Vendor `.so` dosyalarının read-only mount edilmesi deployment gereksinimidir; hangi modülün kullanılacağı UI'da belirlenir. DB connection, internal auth ve secret path bootstrap değerleri bunun dışında altyapı ayarlarıdır.

Worker'ın DB rolü yalnız gerekli metadata'yı okur; job owner/target kolonlarını değiştiremez ve API key hash'lerini okuyamaz. Lifecycle/lease/storage kolonlarının güncellenmesi ve audit insert'leri izinlidir.

## Yükseltme ve doğrulama

Eski token/sertifika seçim modeli desteklenmez. Uyumsuz assignment/runtime seçimleri veya bekleyen unbound işler migration'ı DDL'den önce durdurur; terminal historical jobs korunur ve onlara hayali permission atanmaz. Backup ve açık yükseltme/sıfırlama prosedürü [buradadır](signing-permissions-upgrade.md).

Detaylar: [permissions tasarımı](signing-permissions-design.md), [güvenlik modeli](security-model.md), [deployment](deployment-docker-compose.md), [testler](testing.md). SoftHSM simülasyonu fiziksel SafeNet E2E kanıtı değildir.
