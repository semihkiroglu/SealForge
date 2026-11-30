# Aranabilir principal seçimi, Health durumu ve gösterim saat dilimi

## Amaç

Owner ve imza principal’ı seçimini kolaylaştırmak, Health durumunu daha hızlı okunur yapmak ve UTC kayıtlarını değiştirmeden zamanları yönetici tarafından seçilen saat diliminde göstermek.

## Hedefler

- Belirli bir kullanıcı veya client seçilen her yerde arama sağlamak.
- Kullanıcı etiketlerini tüm etkin kimlik doğrulama realm’lerinde ayırt edilebilir tutmak.
- Health badge değerlerini standartlaştırmak ve Dashboard’da en kötü canlı health-check durumunu göstermek.
- Admin-only Health uyarı listesini Dashboard durumundan ayrı tutmak.
- Zamanları UTC anları olarak saklamak; kullanıcıya gösterilen zamanları uygulama genelindeki IANA saat diliminde biçimlendirmek.
- Yönetici Runtime Settings’ten uygulama genelindeki gösterim zone’unu değiştirene kadar `UTC` kullanmak.
- Mevcut yetkilendirme ve düzenleme davranışını koruyarak Signing Permission oluşturmayı sadeleştirmek.

## Hedef dışı

- Kullanıcı başına saat dilimi tercihi eklemek.
- API zaman gösterimini veya veritabanındaki zaman değerlerini değiştirmek.
- Çoklu token desteği eklemek.
- Signing Permission’ın saklanan `Name` alanını kaldırmak.
- VM’e deploy etmek veya SealForge veritabanına doğrudan erişmek.

## Kısıtlar

- Runtime ayarları mevcut veritabanı tabanlı `RuntimeConfigurationService` üzerinden yönetilir.
- TUI deployment ayarlarını yönetir; uygulama veritabanına doğrudan kayıt yazmaz.
- Gösterim zone’unu deployment environment variable’ı ile yapılandırma. Yönetici Runtime Settings’ten değer kaydedene kadar `UTC` kullan.
- Dashboard tüm kimliği doğrulanmış kullanıcılara açıktır. Health uyarıları admin-only kalmalı ve Dashboard üzerinden sızmamalıdır.
- Signing Permission düzenlemesi, izinleri devre dışı bırakmaya ve geçersiz sertifikaları yönetmeye devam etmelidir.
- Commit mesajları `[skip ci]` içermelidir. Açık onay olmadan VM deploy edilmemelidir.

## Yaklaşımlar

1. **Uygulama geneli DB ayarı ve UTC fallback’i — seçilen yaklaşım.** Uygulama `UTC` ile başlar. Runtime Settings değişiklikleri mevcut runtime configuration tablosunda saklar ve anında uygular. Tek bir formatter UI ve export zamanlarını dönüştürür. Bu yaklaşım environment variable, kullanıcı profili veya şema değişikliği gerektirmez.
2. **Kullanıcı başına saat dilimi.** Her operatöre ayrı kontrol verir; ancak profil durumu, kullanıcı kontrolleri ve daha fazla dönüşüm yolu gerektirir. İstenen uygulama geneli ayarı karşılamaz.
3. **Yalnızca container `TZ` ayarı.** Küçük görünür, ancak Runtime Settings üzerinden anlık değişimi sağlamaz ve formatlamayı prosesin yerel saat dilimine bağımlı bırakır.

## Tasarım

### Principal seçimi

- Create Client ve Client Details owner alanlarını aranabilir autocomplete kontrollerine dönüştür.
- Signing Permission modalında ayrı User/Client radio ve dropdown’ları yerine tür etiketli tek bir aranabilir principal autocomplete kullan.
- Mevcut owner ve job-owner filtrelerini aranabilir tut.
- Kullanıcı etiketlerini `DisplayName` ve tüm realm’lerdeki etkin kimlik kullanıcı adlarından üret. Client’ın owner’ı varsa owner bilgisini bağlam olarak göster; `ApiClient` modelinde username alanı olmadığı için sahte client username’i üretme.
- Username seçerken silinmiş veya devre dışı kimlikleri dışla. Bir kullanıcıda birden fazla etkin realm kimliği varsa seçimi deterministik yap.

### Health

- `Platform health` ve `Signing readiness` bölüm başlıklarını kaldır. Kartların kendi etiketlerini koru.
- Kart etiketlerinin güvenle satır atlamasına izin ver. Başlık ve badge aynı satıra sığmazsa badge’i alta taşı; üst üste binmelerine izin verme.
- `Last checked` bilgisini Refresh kontrollerinden alıp Health açıklama alanına taşı.
- Bildirilen badge durumlarında `Healthy`, `Warning` ve `Unhealthy` değerlerini kullan. `Degraded` değerini `Warning` olarak göster; veri yoksa açık bir `Not reported` durumu koru.
- Dashboard badge’ini en kötü canlı health-check durumundan üret. Ayrı ve admin-only Health uyarı listesini Dashboard’a birleştirme.
- Health detay modalı başlıklarını Title Case biçiminde göster.

### Saat dilimi gösterimi

- Fallback değeri `UTC` olan, doğrulanmış bir IANA saat dilimi runtime ayarı ekle.
- Yönetici Runtime Settings’ten zone kaydedene kadar `UTC` kullan. Saat dilimi environment variable’ı ekleme veya saklama.
- Runtime Settings’e sistemdeki saat dilimlerini seçen bir kontrol ekle. Kaydetme runtime configuration kaydını yazar ve mevcut snapshot’ı anında günceller.
- DB kaydı yokken `UTC` kullan. Yönetici değer kaydettiğinde gösterimi DB kaydı belirlesin.
- Kullanıcıya gösterilen UI zamanlarını ve yönetim export’larını seçilen zone’a dönüştür. Export timestamp’lerine offset ekle; tekrar eden veya yaz saati geçişindeki zamanlar belirsiz kalmasın. Export alanının adı `OccurredAt` olsun; `OccurredAtUtc` olmasın.
- Açık zone veya offset içermeyen zaman girdilerini tarayıcı ya da host proses zone’u yerine uygulama ayarındaki zone’un wall-clock zamanı olarak yorumla. Kaydetmeden önce UTC’ye dönüştür.
- Tarih-only girdileri seçilen yerel tarihin başlangıcındaki gece yarısı olarak yorumla. Audit tarih aralıkları yerel takvim günlerinin tamamını kapsasın; sınırları UTC’ye dönüştür.
- Yaz saati geçişinde var olmayan yerel saatleri reddet. Belirsiz yerel saatlerde standart saat offset’ini kullan.
- Veritabanı kayıtları, ham API zamanları ve makine logları UTC kalsın. Tarih aralığı filtresi UTC anları üzerinden çalışsın; seçilen yerel gün sınırları yapılandırılmış zone üzerinden UTC’ye dönüştürülsün.
- Eski zaman kayıtlarını dönüştürme veya veritabanı şema migration’ı ekleme.

### Signing Permissions

- Oluşturma formundaki manuel Name alanını kaldır. Zorunlu saklanan adı seçilen principal ve sertifika etiketlerinden üret.
- Mevcut izin düzenlenirken saklanan adı değiştirme.
- Etkin tek kayıtlı token varsa disabled Token selector’da göster ve otomatik seç.
- Sertifika seçeneklerini bu token’a göre filtrele. Eski bir izin düzenlenirken devre dışı veya geçersiz mevcut sertifika seçimini göster; yönetici izni devre dışı bırakabilsin veya düzeltebilsin.
- Kullanılabilir token veya uygun sertifika yoksa warning göster ve Create butonunu kapat. New Job modalındaki kullanılamayan izin davranışını izle.
- Oluşturmada Enabled kontrolünü kaldır; yeni izinler varsayılan olarak etkin kalsın. Düzenlemede Enabled kontrolünü koru.
- Fresh-MFA kontrollerini, action lock’larını ve fail-closed servis doğrulamasını koru.

## Kabul kontrolleri

- Create Client ve Client Details owner seçimleri aranabilir olmalı.
- Signing Permission seçimi kullanıcıları ve client’ları birlikte aramalı, türleri açıkça göstermeli ve tüm etkin realm’lerden username kullanmalı.
- Health kartlarında bölüm başlığı olmamalı; badge’ler standart değer kullanmalı; Dashboard en kötü health-check durumunu göstermeli.
- Health uyarıları admin-only Health sayfasında kalmalı.
- Health ve diğer kullanıcıya gösterilen zamanlar, kullanıcı zaman girdileri ve yönetim export’ları ayarlı zone’u kullanmalı; kayıt ve ham API zamanları UTC kalmalı.
- Uygulama varsayılan olarak `UTC` kullanmalı; Runtime Settings zone’u servis yeniden başlamadan değiştirebilmeli.
- Kullanılabilir token/sertifika yoksa Signing Permission oluşturma warning ile engellenmeli; düzenleme geçersiz izinleri devre dışı bırakabilmeli.
- İlgili UI, runtime configuration, installer ve export testleri geçmeli. Kod entegre edildikten sonra son build ve test doğrulaması yapılmalı.
