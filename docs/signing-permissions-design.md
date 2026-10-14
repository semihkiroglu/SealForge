# Sertifika envanteri ve Signing Permissions

Bu kontrat `feat/token-certificate-permissions` içindir; `main`e entegrasyon ayrı karardır.

## Envanter

Token kaydı sertifika seçimi değildir. `registered_tokens` modül, slot, seri/üretici ve kalıcı fiziksel kayıt ID'sini; `token_certificates` tam X.509 DER, SHA-1 thumbprint, tam DER SHA-256 fingerprint ve PKCS#11 CKA_ID'yi saklar. Web kayıt sırasında Worker'ı yeniden tarar; bozuk, okunamayan veya belirsiz envanter sessizce eksik kaydedilmez. Uygunsuz sertifikalar envanterde kalır, ancak yetkilendirilemez. İlk/varsayılan sertifika yoktur.

Uygunluk kontrolü DER, açık code-signing EKU, varsa digital-signature key usage, geçerlilik zamanı, CA olmayan sertifika ve RSA en az 2048 bit veya desteklenen ECDSA eğrisini kapsar. Özel anahtar eşleşmesi CKA_ID yanında rastgele challenge imzasının sertifika açık anahtarıyla doğrulanmasıyla kanıtlanır.

## Permission ve iş hedefi

- UI: **Signing Permissions**, `/admin/signing-permissions`. Bir permission bir kullanıcı **veya** API Client'ı bir kayıtlı sertifikaya bağlar; seçim dropdown'dandır, thumbprint elle girilmez. Aynı sertifikaya birden fazla principal yetkilendirilebilir; aynı principal/sertifika çifti tekrar oluşturulmaz.
- Etkinleştirme fresh-MFA admin oturumu, etkin principal, uygun sertifika ve Worker'ın canlı özel anahtar doğrulamasını gerektirir. PIN/token yokken bile mevcut yetki iptal edilebilir.
- Admin rolü ve API `submit` scope'u tek başına imzalama yetkisi değildir. Web tek seçenek olsa bile açık permission seçer. API multipart isteğinde tek açık **`assignmentId`** gerekir; bu alan permission ID'sidir. `GET /api/v1/signing-permissions` (`submit` scope'u gerekir) yalnız API Client'ın etkin ve yetkilendirilmiş kendi izinlerini listeler; başka principal'ın izinleri dönmez.
- Job principal, permission ID/revision, token/sertifika ID'leri ve SHA-1/SHA-256 kimliğini değişmez saklar. Upload sonunda ve Worker private-key erişiminden önce yeniden yetkilendirilir; scan/key-preflight sırasında değişen yetki de imzalamadan önce kontrol edilir.
- Kuyruktaki revoke, principal disable/expiry, token retire veya permission değişikliği işi reddeder. Revoke/regrant önceki job'a yetkiyi geri vermez. API status/download yalnız kendi API Client'ının işine açıktır; yabancı ID 404 döner. Kullanıcı sahipliği ayrı korunur.
- Native aşama tam slot/seri/üretici, tam DER hash, CKA_ID, tekil alias ve kriptografik key eşleşmesini doğrular. ENV, hazır config, subject veya ilk slot/sertifika fallback'i yoktur. Başarı kanıtı job hedefiyle eşleşmelidir; timestamp ve verification zorunludur ve boş `signing.timestamp_url` imzalamayı engeller — timestamp'i atlayan veya devre dışı bırakan bir yol yoktur.

## Yapılandırma ve güvenlik

UI runtime ayarlarının tek kaynağı UI + PostgreSQL'dir. Token/slot/modül kaydı ilişkisel tablolardadır; ek tarama modülleri `pkcs11.modules`, TSA URL'i `signing.timestamp_url`, PIN persistence `token.pin_persist` ve diğer Settings alanları kanonik runtime kayıtlardır. ENV hiçbirini override etmez. OpenSC keşif için imajda bulunur; otomatik signing hedefi değildir. Vendor `.so` salt okunur mount'u deployment gereksinimi, kullanılacak modülün seçimi UI işlemidir.

DB bağlantısı, internal authentication ve secret/lease yolları gibi altyapı/bootstrap değerleri gerektiğinde ENV/file kaynağında kalır. PIN yalnız browser WebCrypto → encrypted envelope → Worker'ın kısa ömürlü lease yolundadır; düz metin DB'ye veya runtime config'e taşınmaz. PIN zeroization, token-kapsamlı soft-lock, fresh-MFA re-enable ve audit korunur.

V1 bir **etkin fiziksel token**, birden fazla sertifika ve permission destekler. Tek-token sınırı `registered_tokens` etkin kayıt unique index'indedir; permission sayısında değildir. V2 çoklu token için kalıcı token/sertifika/job kimlikleri hazırdır; çoklu Worker/topoloji bu çalışmanın kapsamı değildir. Token removal kaydı emekli eder; audit/sertifika/permission geçmişini silmez. Yeniden kayıt yeni ID alır ve eski yetkileri devralmaz.

## Uyumluluk ve kabul

Geriye dönük uyumluluk yoktur. Eski global seçim ve runtime alias'ları okunmaz; migration bunları otomatik yetkiye dönüştürmez ve uyumsuz signing state varken DDL'den önce açık hata verir. [Güvenli yükseltme ve arşiv/reset talimatı](signing-permissions-upgrade.md) uygulanır; sessiz veri kaybı ve destructive downgrade yoktur.

Unit, integration, security/regression ve gerçek SoftHSM/Jsign testleri fiziksel SafeNet testi yerine geçmez. Build/test sonuçları ve fiziksel test durumu teslimde ayrı belirtilir. Kullanıcı talimatıyla commitler `[skip ci]` taşır; tetiklenmeyen CI için başarı iddiası yapılmaz.
