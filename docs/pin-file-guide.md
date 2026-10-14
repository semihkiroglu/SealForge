# PIN koruma ve yaşam döngüsü

PIN'in tek provisioning yolu browser WebCrypto → şifreli zarf → Worker encrypted store → kısa ömürlü RAM lease'idir. Düz metin PIN dosyası, `secrets/` PIN mount'u veya geliştirme fallback'i yoktur. `token_pin` yalnız Worker içindeki mantıksal secret adıdır; kalıcı plaintext dosya değildir.

## PIN sağlama

1. Admin → Tokens'a HTTPS üzerinden girin. Add Token wizard'ında fiziksel kimliği seçin; PIN isteyen veya public sertifika göstermeyen token da seçilebilir.
2. PIN'i yalnız tarayıcıdaki password input'una girin. Input Blazor/.NET modeline bağlı değildir.
3. Browser, Worker RSA-2048 public SPKI key'ini alır; PIN'i AES-256-GCM ile şifreler, rastgele AES key'ini RSA-OAEP-SHA256 ile sarar.
4. Web yalnız encrypted envelope'ü internal `/api/v1/pin/blob` ucuna iletir. Fresh-MFA admin kontrolü uygulanır; plaintext PIN backend'e veya PostgreSQL'e gitmez.
5. PIN provision edildikten sonra Verify & Save, public ve PIN-protected sertifikaları authenticated Worker oturumundan envantere alır. Permission aktivasyonu ayrıca canlı certificate/private-key proof gerektirir.

Zarfın alanları yalnız `keyId`, `version`, `wrappedKey`, `nonce`, authenticated `ciphertext`'tir. RSA private key Worker'dan çıkmaz. Yanlış key ID veya AES-GCM/RSA doğrulama hatası fail-closed'dur.

## Saklama ve lease

`/var/lib/sealforge/pin` owner-only `0700`; encrypted blob `0400`, Worker UID/GID `1654:1654`'tür. PIN persistence seçimi `token.pin_persist` anahtarıyla yalnız UI + PostgreSQL'den yapılır; key material DB'ye taşınmaz.

- Varsayılan `false`: RSA key süreç-yereldir; Worker restart yeni key üretir. Eski key ile şifrelenmiş zarf kabul edilmez, PIN yeniden girilir.
- `true`: RSA key ve encrypted blob Worker secret volume'ünde owner-only saklanır; uygun key/blob Worker restart sonrasında kullanılabilir. Bozuk/missing key sessizce başarılı sayılmaz; re-entry gerekir.

Worker plaintext'i yalnız kullanım süresince bellekte tutar ve `/dev/shm/sealforge-leases` altındaki tmpfs'e owner-only lease olarak materialize eder. `Pkcs11KeyAccessProvider` login süresince lease'i okur; `JsignSigningTool` `--storepass file:<lease-path>` geçirir; `HardwareTokenStatusProbe` yalnız sanitize edilmiş availability metadata'sını okur. Disposal lease byte'larını sıfırlar ve dosyayı kaldırır. PIN DTO/log/audit/DB/ENV/API response veya komut argümanı olamaz.

```bash
docker compose exec -u 1654 sealforge-worker-jsign \
  stat -c '%a %u:%g %n' /var/lib/sealforge/pin/encrypted-pin.blob
```

İçeriği `cat`, `strings`, debug log veya process inspection ile göstermeyin. Durum çıktısı hiçbir PIN/key/blob içeriği sunmaz.

## Hata, zeroization ve recovery

Başarısız native PIN oturumu stored blob'u native session gate bırakılmadan önce zeroize eder. Böylece kuyruktaki başka bir çağrı aynı başarısız PIN'i otomatik tekrar kiralayamaz; token'ın fiziksel retry sayacı tüketilmez. Polling PIN'sizdir, login'i tekrar denemez.

Signing/permission validation hatası token-kapsamlı soft-lock ve audit yolunu kullanır; hardware token'ı sıfırlamaz. `PIN_REQUIRED_REENTRY` durumunda Admin → Tokens detay modalından PIN yeniden provision edilir. Soft-lock için fresh MFA ve açık onay ifadesiyle re-enable gerekir. Eski registration'ın kilidi yeni token kimliğine aktarılmaz.

## PC/SC yeniden başlatma

USB hotplug, tam bir çalışan pcscd sidecar'ını sınırlı süreli helper ile doğrudan restart eder; Worker'a dokunmaz. Ardından bounded active reachability probe çalışır. Helper başarısızlığı `failed`/`timeout`, başarı `verified` sonucu verir.

- Worker idle iken yalnız pcscd restart: encrypted blob ve süreç-yerel key korunur; sonraki işlem yeni PC/SC context açar.
- Aktif signing sırasında pcscd restart: context geçersizleşebilir; preflight/Jsign hatası signing'i kapatır, ilgili soft-lock/PIN recovery uygulanır. Başarılı timestamp ve final verifier olmadan çıktı yayımlanmaz.
- Worker restart: ephemeral key her durumda kaybolur; persistent key yalnız geçerli stored material varsa kullanılabilir.

```bash
# Sidecar'a özgü bakım; Worker dependency'sini restart ettirmeyin:
docker compose restart --no-deps sealforge-pcscd
```

Düz `docker compose restart sealforge-pcscd`, dependency restart ayarıyla Worker'a zincirlenebilir; aktif işi keser ve ephemeral key'i kaybettirir. Deployment'ın aynı Compose dosya listesini kullanın.

[Deployment](deployment-docker-compose.md), [güvenlik modeli](security-model.md), [Tokens kontratı](tokens-page-design.md) ve [yükseltme](signing-permissions-upgrade.md) ayrıca bağlayıcıdır.
