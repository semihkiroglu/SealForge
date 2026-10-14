# Fiziksel token uçtan uca testi

Fiziksel SafeNet veya başka PKCS#11 token testi, SoftHSM testi değildir. Bu
hostta fiziksel token bulunmadığında fiziksel E2E **yapılmadı** olarak
raporlanır; başarılı simülasyon onun yerine sayılmaz.

## Ön koşullar

- Linux hostta çalışan Web + Worker + PostgreSQL ve USB/pcscd deployment'ı.
- Admin → Tokens'ta kayıtlı fiziksel token ve tam sertifika envanteri.
- Browser-encrypted PIN provisioning tamamlanmış olmalı. Script PIN istemez,
  PIN ENV/file akışı oluşturmaz ve token'a doğrudan Jsign komutu göndermez.
- Admin → Signing Permissions'ta API Client'a ilgili sertifika açıkça
  yetkilendirilmiş olmalı. Client `submit`, `status`, `download` scope'larına
  sahip olmalı.
- Admin → Settings → Signing'de timestamp URL'i; gerekli vendor `.so` dosyası
  salt okunur deployment mount'unda, modül seçimi UI'da.
- Test makinesinde `python3` ve `osslsigncode`; HTTPS ve imzalama/TSA trust
  kökleri.

Önce PIN'siz bağlantı/hardening kontrolü için
`bash tests/ci/smoke-test-usb-token.sh` kullanılabilir. Bu tanılama imzalama
izni veya imza başarısı kanıtı değildir.

## Gerçek API/Worker akışı

API credential'ını shell argument veya ENV'ye yazmayın. Kendi kullanıcınıza
ait, yalnız owner erişimli (regular file, grup/diğer izni yok, içinde `sf_`
önekli tek credential bulunan) bir credential dosyası hazırlayın; bu dosya
**PIN değildir**. Credential'ı chat/log'a koymayın. Permission ID'sini UI'dan
veya `GET /api/v1/signing-permissions` sonucundan alın.

```bash
bash tests/ci/smoke-test-physical-token.sh \
  --base-url https://sealforge.example.com \
  --assignment-id <permission-uuid> \
  --api-key-file /secure/path/client.key \
  --test-file /path/unsigned.exe \
  --ca-file /path/https-ca.pem \
  --signing-ca-file /path/signing-and-tsa-ca.pem
```

Güvenilir public HTTPS/signing CA'ları sistem trust'ında varsa ilgili CA
argümanı atlanabilir; TLS doğrulamasını kapatan seçenek yoktur.
`--base-url` credential'sız bir HTTPS origin olmalıdır (path/query/fragment
kabul edilmez). `--assignment-id` Signing Permissions ekranındaki tam kanonik
UUID olmalıdır. `--test-file` en fazla 16 MiB, EXE/DLL uzantılı ve güvenli
dosya adlı olmalıdır. İş bekleme süresi `--timeout` ile 1–900 saniye arasında
ayarlanır (varsayılan 180). Parametreler için `--help` kullanın.

Script:

1. Credential dosyasının owner/mode ve açık assignment UUID'sini doğrular;
   sonra `GET /api/v1/signing-permissions` ile yalnız bu client'a ait
   kullanılabilir permission'ı kabul eder.
2. Artifact'ı explicit `assignmentId` ile gerçek API'ye yükler.
3. Kuyruk → Worker → native hedef/key eşleşmesi → Jsign → zorunlu timestamp →
   verification sonucunu bounded süreyle takip eder.
4. Yalnız `ReadyForDownload` işini aynı API Client'la indirir, bağımsız
   `osslsigncode verify` çalıştırır.
5. Geçici test çıktılarını temizler. Stack'i başlatmaz/kapatmaz, token'ı
   yeniden yapılandırmaz, başarısız imzayı tekrar denemez.

Script yalnız EXE/DLL test örneklerini kabul eder. MSI/NUPKG kapsamı otomatik
SoftHSM regression testlerinde ayrıca doğrulanır. Donanım token kimliği ve
takılı olduğu host operator tarafından doğrulanmalıdır.

## Negatif kabul

Farklı bir API Client aynı job'ı sorgulayınca/indirince 404 almalıdır. Yetkisiz
veya eksik assignment yeni işi reddetmelidir. Test için hazırlanan bekleyen bir
permission revoke edildiğinde Worker private-key erişimi olmadan işi
`SIGNING_PERMISSION_DENIED` ile bitirmelidir. Bu kontroller otomatik
integration/security testlerinde de kapsanır; production permission'larını bu
amaçla rastgele değiştirmeyin.

Hata durumunda Admin Jobs'taki ErrorCode ve audit kayıtlarını inceleyin.
PIN/anahtar hatasında otomatik tekrar yoktur: encrypted PIN provisioning,
soft-lock re-enable ve fresh MFA prosedürünü uygulayın. Eski kurulumlar için
[yükseltme talimatı](signing-permissions-upgrade.md) geçerlidir.
