# Signing Permissions mimarisine yükseltme

## Önemli sınır

Eski tek-sertifika modeliyle geriye dönük uyumluluk yoktur. Yeni sürüm eski thumbprint seçiminden permission üretmez; token label/slot benzerliğinden yetki devralmaz. PIN/özel anahtar için veri taşıma yapılmaz. Eski veritabanını yeni sürüme bağlayıp otomatik başarı beklemeyin.

`CertificateSigningPermissions` migration'ı şu durumların herhangi birinde **DDL başlamadan** `SEALFORGE_UPGRADE_REQUIRED` hatası verir:

- Eski signing assignment kaydı bulunması.
- Eski global token/sertifika seçim anahtarları (`token.selected_*`, `token.source_lib`, `token.registered_*`, `token.certificate_inventory`), eski modül-listesi anahtarları (`PKCS11_EXTRA_LIBS` varyantları) veya eski adlandırmalı ayar anahtarlarından birinin runtime configuration'da bulunması.
- Eski iş kuyruğunda Created, Queued, Processing, BlockedByTokenState veya AwaitingAdminApproval durumunda iş bulunması (permission bağı kurulmamış, bekleyen işler).

İşlem PostgreSQL migration transaction'ı içinde geri alınır; assignment, envanter ve iş geçmişi sessizce silinmez. Uygulama bu uyumsuzlukta başlamaz. Migration downgrade desteklemez; permission, sahiplik veya envanteri düşüren bir `Down` işlemi yerine açık hata verir.

## Önerilen yol: eski kurulumu arşivle, yeni veritabanı aç

1. Eski uygulamayla yeni iş kabulünü durdurun. Çalışan işleri tamamlayın; bekleyenleri açıkça iptal edin. Worker'ın durduğunu doğrulayın.
2. Eski sürümün Admin → Backup & Restore ekranından PostgreSQL yedeğini alın. Audit/job geçmişini gerekiyorsa ayrıca dışa aktarın. PostgreSQL yedeği artifact volume ve şifreleme anahtarlarını içermez: artifact, protector/data-protection secret volume'ları ve gereken şifreli PIN-store yedeğini de ayrı koruyun.
3. Yedeğin okunabildiğini ve **ayrı, geçici bir veritabanına geri yüklenebildiğini** doğrulayın. Eski veri volume'larını silmeyin; `docker compose down -v` kullanmayın. Veri saklama politikanız tamamlanmadan eski volume'ları kaldırmayın.
4. Yeni kurulum için farklı Compose project/veritabanı/volume adları kullanın. Eski `.env`'i kopyalamak yerine yeni `.env.example` üzerinden yalnız altyapı/bootstrap/deployment değerlerini hazırlayın. Mevcut secret'ları eski yedeğin decryption ihtiyacı için saklayın; yeni kuruluma eski runtime seçim değerlerini aktarmayın.
5. Yeni DB'ye migration'ları uygulayıp initial setup'ı tamamlayın. Admin → Settings → Signing ekranında timestamp URL'ini ve ek Linux `.so` tarama yollarını yönetin. Modül dosyalarını salt okunur deployment mount'u ile sağlayın.
6. Admin → Tokens → Add Token wizard'ında fiziksel kimliği seçin; PIN isteyen veya public sertifika göstermeyen token seçilebilir. Önce PIN'i browser-encrypted akışla sağlayın, ardından Verify & Save ile Worker'ın authenticated tam envanterini kaydedin. Tek varsayılan sertifika yoktur. Admin → Signing Permissions içinde her principal için sertifikayı açıkça dropdown'dan seçip yetki verin.
7. Web/API'de açık permission seçerek test edin. API Client'ın yalnız kendi işini sorgulayıp indirebildiğini ve revoke edilen kuyruk işinin imzalanmadığını doğrulayın. Fiziksel SafeNet E2E'yi ayrıca çalıştırın.

Eski veritabanını yeni kurulumda restore etmek reset değildir: eski signing state migration guard'ına tekrar takılır. Eski sürüm/yedek ayrı arşiv olarak erişilebilir kalmalıdır.

## Yerinde yükseltme hangi durumda mümkündür?

Yalnız eski signing assignment ve global token/alias kayıtları olmayan, bekleyen imzalama işi olmayan kurulumlar doğrudan migration'dan geçer. Kullanıcılar, kanonik Settings değerleri, audit ve tamamlanmış job geçmişi korunur; yeni envanter/permission tabloları ve iki yeni runtime ayarı eklenir.

Eski API işlerinde API Client sahipliği tutulmadığından bu sahiplik tahmin edilmez: bunlar yeni API üzerinden indirilemez/sorgulanamaz, admin arşivinde kalır. Önceki etkileşimli işlerin mevcut UserId sahipliği korunur. Historical job'lar yeni yetkiyle tekrar imzalanmaz.

İçinde eski kayıtlar bulunan veritabanı için otomatik dönüştürme veya delete/trim script'i sağlanmaz. Bunları yerinde kaldırmak istiyorsanız ayrı bir yedek/retention planı ve açık operator veri-silme kararı gerekir; en güvenli seçenek arşiv + yeni DB'dir.

## Geri dönüş

Yeni tabloları düşürüp eski uygulamayı aynı DB üzerinde başlatmayın. Eski uygulama imajını, doğrulanmış eski veritabanı yedeğini ve onun eşleşen secret/artifact yedeklerini **ayrı kurulumda** restore edin. Yeni sürümde oluşturulmuş permission/job verileri geri dönüş sırasında sessizce silinmez; yeni kurulumu da arşiv olarak koruyun.
