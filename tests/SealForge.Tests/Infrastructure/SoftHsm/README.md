# SoftHSM Test Token Setup

Test ortamında Jsign PKCS#11 signing testleri için SoftHSM tabanlı test token altyapısı.

## Hızlı Başlangıç

```bash
# Token oluşturma (idempotent)
chmod +x setup.sh
eval "$(./setup.sh)"

# Ortam değişkenleri:
echo "SOFTHSM2_CONF=$SOFTHSM2_CONF"
echo "TOKEN_LABEL=$TOKEN_LABEL"
echo "TOKEN_PIN=$TOKEN_PIN"
echo "CERT_ID=$CERT_ID"
```

## Dosyalar

| Dosya | Açıklama |
|-------|----------|
| `setup.sh` | SoftHSM token'ı oluşturur, RSA key + self-signed cert üretir, PKCS#11 token'a yükler |
| `SoftHsmTokenFixture.cs` | xUnit test fixture'ı — `InitializeAsync()` ile token'ı başlatır, `DisposeAsync()` ile temizler |
| `SoftHsmTokenSigningTests.cs` | Token erişilebilirlik ve PKCS#11 signing testleri |

## Gereksinimler

- `softhsm2` (libsofthsm2 + softhsm2-util)
- `opensc` (pkcs11-tool)
- `openssl`

Ubuntu/Debian: `sudo apt-get install softhsm2 opensc openssl`

## Token Yapılandırması

- Token label: `SealForgeTest`
- PIN: `12345678`
- Key ID: `A1B2`
- Key tipi: RSA 2048-bit
- Sertifika: Self-signed X.509, 10 yıl geçerli
- Subject: `CN=SealForge Test Signing, O=SealForge Test, OU=Development`

## Test Fixture Kullanımı

```csharp
public class MySigningTests : IAsyncLifetime
{
    private readonly SoftHsmTokenFixture _hsm = new();

    public async Task InitializeAsync() => await _hsm.InitializeAsync();
    public async Task DisposeAsync() => await _hsm.DisposeAsync();

    [Fact]
    public void CanSign()
    {
        // _hsm.Softhsm2Conf, _hsm.TokenPin, _hsm.CertId
    }
}
```

## CI (GitHub Actions)

Test workflow'u otomatik olarak `softhsm2` ve `openc` paketlerini kurar ve
`setup.sh` ile token'ı başlatır. Bkz. `.github/workflows/test.yml`.

## Jsign ile Kullanım

```bash
jsign --storetype PKCS11 \
      --keystore /usr/lib/softhsm/libsofthsm2.so \
      --alias sealforge-test-key \
      --storepass 12345678 \
      myfile.exe
```
