# Tokens UI kontratı

## Amaç

Tokens, fiziksel token kaydı ve tam X.509 envanterini yönetir. Bir signing sertifikasını varsayılan seçmez. Kullanıcı/API Client'ın hangi sertifikayı kullanabileceği [Signing Permissions](signing-permissions-design.md) üzerinden belirlenir.

## Liste ve modallar

- Başlık sağında Add Token düğmesi bulunur. V1 tek fiziksel kayıt gösterdiği için yapay bir liste filtresi bulunmaz; discovery listesi Add Token modalının içindedir.
- Add Token kayıt wizard'ını modal açar. V1 tek enabled physical registration destekler; aktif token varken ikinci kayıt açılmaz.
- Satır sonundaki Details düğmesi detay modalını açar. Runtime mutation veya PIN formu liste satırına gömülmez.
- Uzun modallar kaydırılabilir; certificate thumbprint/modül yolları taşmadan okunur. Alert'ler ve iç gruplar tutarlı padding/gap kullanır.

## Kayıt akışı

1. Worker'ın yapılandırılmış modüllerindeki token kimlikleri PIN'siz discovery ile gösterilir. Seçim modül + slot + seri + üreticiye bağlıdır, ilk token fallback'i yoktur.
2. Kullanıcı fiziksel kimliği kontrol eder. Discovery'de PIN isteyen veya henüz certificate göstermeyen bir token, şifreli PIN adımına geçebilmelidir; discovery çıktısı tam yetkilendirilmiş inventory sayılmaz.
3. PIN browser WebCrypto ile şifrelenip Worker'a provision edilir. Plaintext PIN Web backend'e, PostgreSQL'e veya ENV'ye gitmez. PIN persistence yalnız UI + PostgreSQL ayarıdır; key material Worker-only saklanır.
4. Kayıt sırasında Worker taze authenticated inventory alır; public ve PIN-protected sertifikalar tam DER/CKA_ID ile okunur. Eksik/bozuk inventory ve identity değişimi kayıt işlemini durdurur. Herhangi bir hata sessiz kısmi kayıt üretmez.
5. Envanter kaydedilir. Code-signing'e uygun olmayan/expired/keysiz sertifikalar signing authority oluşturmaz. Permission aktivasyonu private-key proof ve fresh MFA gerektirir.

PIN veya native oturum hatası zeroize/soft-lock recovery yoluna gider; polling yanlış PIN'i otomatik tekrar denemez. PIN düz metin process argument olarak geçirilmez.

## Detaylar

Detay modalı fiziksel kayıt kimliği, slot/modül, tam certificate envanteri, encrypted PIN durumu ve **yalnız bu registration'ın** key failure state'ini gösterir. Retired bir token'ın soft-lock'u başka fiziksel kayıt için geçerli değildir.

Token retirement mevcut sertifika/permission kayıtlarını farklı fiziksel token'a taşımaz. Retired hedefe ait permissions runtime'da fail-closed'dur. Geçmiş audit/jobs korunur; tekrar enrollment yeni kalıcı kimliktir.

## Güvenlik kabulü

- Fresh MFA gerektiren mutation'lar browser-only görünür kontrolle korunmuş sayılmaz; service ve Worker boundary'sinde de yetki/identity doğrulanır.
- UI'da serbest signing thumbprint alanı yoktur. Certificate, envanterden permission oluştururken seçilir.
- Wizard iptali geçici PIN alanını temizler; server-side persisted config veya başka token'ın permission'ını sessiz değiştirmez.
- V1 bir token, çok sertifika, çok permission destekler. V2 hazırlığı collection/kalıcı identity modelidir; V1'e ENV/global singleton certificate fallback'i eklenmez.

[Upgrade talimatı](signing-permissions-upgrade.md) ve [fiziksel E2E prosedürü](physical-token-smoke-test.md) bağlayıcıdır. Görsel inceleme insan onayı değildir; physical SafeNet olmadan hardware E2E tamamlandı denmez.
