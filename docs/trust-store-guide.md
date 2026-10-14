# CA güven deposu rehberi

Bu doküman, tek seferlik (one-shot) CA init konteynerinin operatör onaylı CA
sertifikalarını SealForge worker'ının tükettiği salt-okunur trust store'a nasıl
eklediğini anlatır.

## Amaç ve sınır

Yalnız root çalışan `sealforge-worker-ca-init` servisi mount edilen CA
sertifikalarını import eder ve Compose uzun ömürlü worker'ı başlatmadan önce
başarıyla çıkar. Oluşan named volume; işletim sistemi, kurulu trust-store
hook'ları, Debian hook'u bulunduğunda Java runtime'ı ve bu store'ları kullanan
araçlar tarafından kullanılabilir. Worker doğrudan UID/GID `1654:1654` olarak
başlar ve trust bakımı asla yapmaz.

Bu mount **özel anahtar deposu değildir** ve Jsign'e kod imzalama sertifika
zinciri sağlamaz. Burada import edilen her sertifika worker içinde bir trust
anchor veya zincir kurma girdisi olur; bu nedenle CA sertifikaları kamuya açık
malzeme olsa da host dizinine yazma erişimi güvenlik açısından hassastır. Worker
yeniden oluşturulan bundle'ı doğrulayıcılarına verir (Compose'daki
`Worker__VerificationTrustStorePath` bu bundle'a işaret eder); tek başına CA
import etmek artifact doğrulamasının yerine geçmez.

## Dizin yapısı

Her `.crt` dosyasına PEM kodlu tek bir X.509 sertifikası yerleştirin:

```text
sealforge-deployment/
└── trust/
    ├── organization-root-ca.crt
    ├── organization-issuing-ca.crt
    └── timestamp-service-ca.crt
```

Deployment öncesi her sertifikayı inceleyin ve genel CA girdisini tüm
capability'leri düşürülmüş init konteynerinin okuyabileceği hale getirin:

```bash
chmod 0755 trust
chmod 0644 trust/*.crt
openssl x509 -in trust/organization-root-ca.crt \
  -noout -subject -issuer -fingerprint -sha256
```

## Kabul edilen girdi

Güncel konteyner import yolu şunları güvenilir şekilde destekler:

- PEM kodlu X.509 CA sertifikaları
- `.crt` dosya uzantısı
- dosya başına tam olarak bir sertifika

Önemli uygulama ayrıntıları:

- Init script yalnızca `*.crt` dosyalarını tarar. `.pem` uzantılı dosyalar
  uyarıyla reddedilir — Debian `update-ca-certificates` yapılandırılmış yerel
  sertifika dizininde yalnızca `.crt` ile biten dosyaları işler. Tek sertifikalı
  bir PEM dosyasını mount etmeden önce `.crt` olarak yeniden adlandırın.
- Her `.crt` dosyası import öncesi PEM zarfı olarak ve `openssl x509 -noout` ile
  doğrulanır. Doğrulamadan geçmeyen dosyalar (DER, PKCS#7, özel anahtar,
  çok sertifikalı bundle, iz bırakan ek yük) içeriği yazdırılmadan reddedilir.
- Doğrulama transactionaldır: adaylardan biri reddedilirse init konteyneri
  paylaşılan CA store'u değiştirmeden sıfır dışı kodla çıkar ve Compose worker'ı
  başlatmaz.
- Yönetilen store düz dosya sözleşmesine sahiptir; `sealforge-local/` içinde
  beklenmeyen bir dizin bulunursa import veri kaybını önlemek için hata vererek
  durur. Doğrulama geçtikten sonra önceki çalıştırmalardan kalan
  `sealforge-local/` anchor'ları ve `sealforge-*.pem` linkleri temizlenir;
  kaldırılan veya değiştirilen sertifikalar sonraki çalıştırmada kalıcı olmaz.

`trust/` içine özel anahtar, PKCS#12 dosyası, özel malzeme içeren token
sertifikası veya ilgisiz sır koymayın.

## Docker Compose mount

`docker-compose.yml`, container yolunu sabit tutarken host dizininin override
edilmesine izin verir:

```yaml
sealforge-worker-ca-init:
  volumes:
    - ${TRUST_DIR:-./trust}:/etc/ssl/certs/sealforge:ro
    - ca-store:/etc/ssl/certs

sealforge-worker-jsign:
  volumes:
    - ca-store:/etc/ssl/certs:ro
```

Operatör girdi dizinini yalnızca tek seferlik init konteyneri mount eder. Worker
oluşturulan `ca-store` volume'ünü salt okunur görür; Web, nginx, postgres ve özel
pcscd sidecar'ı ne trust girdisini ne de oluşturulan store'u görür.

## Tek seferlik CA import

Compose, `sealforge-worker-ca-init` servisinin gerçek entrypoint'i olarak
`/usr/local/bin/sealforge-import-trust.sh` çalıştırır. Servis root olarak çalışır
çünkü `/etc/ssl/certs` dizinini yönetmeli, dağıtım trust-store hook'larını
çalıştırmalı ve oluşturulan volume'e sahip olmalıdır; `cap_drop: ALL`,
`no-new-privileges:true` ve `network_mode: none` taşır. Geçici root dosya sistemi
yazılabilir kalır çünkü `update-ca-certificates` dağıtım hook'larını (Java
`cacerts` deposu dahil) çalıştırır; uzun ömürlü worker ve pcscd sidecar'ı
salt-okunur kalır.

Script:

1. Salt-okunur `/etc/ssl/certs/sealforge/` girdisini yalnızca `.crt` için tarar
   (`.pem` dosyaları uyarıyla reddedilir).
2. Tam PEM zarfını ve X.509 yükünü doğrular; kabul edilen her dosyayı paylaşılan
   volume dışında, çalıştırılamaz (0644) bir anlık görüntü olarak hazırlar.
3. Adaylardan biri reddedilirse store'u değiştirmeden çıkar; aksi halde
   `/etc/ssl/certs/sealforge-local/` içindeki bayat yönetilen anchor'ları ve
   `sealforge-*.pem` linklerini temizler.
4. Doğrulanmış seti paylaşılan volume'deki `/etc/ssl/certs/sealforge-local/`
   dizinine `sealforge-` öneki ve `0644` moduyla kurar.
5. Onaylı set boş olsa bile aşağıdaki komutu çalıştırır. Bu; geri
   çekilen/iptal edilen anchor'ları kaldırır ve `/etc/ssl/certs/ca-certificates.crt`
   ile kurulu dağıtım hook'larını yeniden üretir.

   ```bash
   update-ca-certificates --fresh \
     --localcertsdir /etc/ssl/certs/sealforge-local \
     --etccertsdir /etc/ssl/certs
   ```

6. Çıkar. Compose worker'ı ancak `service_completed_successfully` sonrası
   başlatır.

Özel anchor'ları paylaşılan volume'de tutmak önemlidir: symlink'ler ayrı worker
konteynerinde çözülmelidir, init konteynerinin geçici root dosya sistemine değil.
Worker mount'u salt okunurdur. Docker, named volume'lar için taşınabilir bir
per-mount `noexec` seçeneği ifade edemez; bu yüzden import edilen normal dosyalar
çalıştırılamaz (`0644`) ve worker ayrıca salt-okunur root dosya sistemine, hiç
capability'ye ve `no-new-privileges:true`'ya sahiptir.

## Trust değişikliklerini uygulama

Her yeni sertifikayı doğrulayın, tek seferlik importer'ı paylaşılan volume'e karşı
yeniden çalıştırın, sonra worker'ı restart edin:

```bash
docker compose run --rm --no-deps sealforge-worker-ca-init
docker compose restart sealforge-worker-jsign
docker compose logs sealforge-worker-jsign
```

Bu komutları çalışan deployment'la aynı `-f` dosya listesiyle çağırın. Yalnızca
worker'ı restart etmek trust'ı **yeniden import etmez**. Importer, onaylı `.crt`
dosyası kalmasa bile bayat yönetilen anchor'ları temizleyip bundle'ı yeniden
kurar; böylece sertifika kaldırma named volume'ü silmeden uygulanır. Bu nedenle
boş seçilmiş bir `TRUST_DIR` tüm özel SealForge anchor'larını bilinçli olarak
kaldırır; importer'ı yeniden çalıştırmadan önce çözümlenen host yolunu
doğrulayın.

## Import doğrulama

Önce oluşturulan salt-okunur kopyanın var olduğunu, kodlanmış gövdesini
yazdırmadan doğrulayın:

```bash
docker compose exec sealforge-worker-jsign \
  openssl x509 -in /etc/ssl/certs/sealforge-local/sealforge-organization-root-ca.crt \
  -noout -subject -issuer -fingerprint -sha256
```

Sonra mount edilen bir root sertifikasını yeniden kurulan CA bundle'ına karşı
doğrulayın:

```bash
docker compose exec sealforge-worker-jsign \
  openssl verify \
  -CAfile /etc/ssl/certs/ca-certificates.crt \
  /etc/ssl/certs/sealforge-local/sealforge-organization-root-ca.crt
```

Bir issuing/intermediate CA için root'unu ayrı bir `.crt` dosyası olarak mount
edin ve temsili bir leaf sertifikasını amaçlanan zincirin tamamıyla doğrulayın.
`openssl verify` X.509 sertifika girdisi bekler; imzalı EXE, DLL, MSI veya NUPKG
artifact'lerinin doğrulaması bu komutun işi değildir — onlar için aşağıdaki
bölümü kullanın.

## Artifact doğrulama

İmzalama hattı, her doğrulama adımında bu yeniden kurulan bundle'ı kullanır ve
imzasız artifact, güvenilmeyen signer, güvenilmeyen timestamp imzalayıcısı, eksik
timestamp veya doğrulayıcı çalıştırma hatasında fail-closed davranır.

EXE, DLL ve MSI artifact'leri için worker şu komutun eşdeğerini kullanır (zorunlu
beklenen signer parmak izi flag'i dahil):

```bash
EXPECTED_SIGNER_SHA256='<permission sertifikasının 64 karakterlik SHA-256 parmak izi>'
ARTIFACT_PATH='/var/lib/sealforge/artifacts/<artifact>'
docker compose exec sealforge-worker-jsign \
  osslsigncode verify \
  -require-leaf-hash "sha256:$EXPECTED_SIGNER_SHA256" \
  -in "$ARTIFACT_PATH" \
  -CAfile /etc/ssl/certs/ca-certificates.crt \
  -TSA-CAfile /etc/ssl/certs/ca-certificates.crt
```

Hem signer sertifika zinciri hem de RFC 3161 timestamp zinciri başarıyla
doğrulanmalıdır. Worker `-ignore-timestamp` kullanmaz ve başarılı signer/timestamp
doğrulamasını açıkça raporlamayan çıktıyı reddeder.

NuGet paketleri için Worker aynı sistem güven deposuna karşı aşağıdaki
komutun eşdeğerini çağırır:

```bash
EXPECTED_SIGNER_SHA256='<permission sertifikasının 64 karakterlik SHA-256 parmak izi>'
ARTIFACT_PATH='/var/lib/sealforge/artifacts/<artifact.nupkg>'
docker compose exec sealforge-worker-jsign \
  dotnet nuget verify --all "$ARTIFACT_PATH" --certificate-fingerprint "$EXPECTED_SIGNER_SHA256"
```

`--all` doğrulamayı kapsamlı tutar; `--certificate-fingerprint` beklenen
imzalayıcıyı kısıtlar. Worker eksik veya biçimi bozuk parmak izini aracı
çalıştırmadan reddeder; doğrulamada farklı imzalayıcı çıkarsa iş başarısız olur.
Yer tutucuları gerçek permission sertifikası ve artifact yoluyla doldurun;
komutları parmak izi seçeneğini çıkararak çalıştırmayın.

Bu komutlar worker davranışının teşhis eşdeğerleridir; bu nedenle worker'ın
zorunlu kıldığı beklenen signer parmak izi flag'lerini atlamayın. Elle kopyalanan
bir çıktı artifact'ini başarı kanıtı saymayın; indirilebilirlik için job'un
`ReadyForDownload` durumuna ulaşması gerekir.

## Güvenlik kuralları

- `trust/` dizinine host yazma erişimini deployment yöneticileriyle sınırlayın.
- Oluşturulan store'u worker'da salt okunur tutun. Worker'ı veya pcscd
  sidecar'ını asla `privileged: true` ile çalıştırmayın; fiziksel USB erişimi
  deployment rehberinde anlatılan özel least-privilege sidecar'ı kullanır.
- Import öncesi sertifikanın subject, issuer, geçerlilik, parmak izi ve amacını
  inceleyin. Kötü niyetli veya aşırı geniş bir root, worker içindeki güven
  kararlarını bozabilir.
- Private/kurumsal CA'lar yönetildiğinde ve gerekli istemcilere/servislere
  dağıtıldığında geçerli production seçeneğidir; test ortamlarıyla sınırlı
  değildir.
- Sertifika kaldırma veya değiştirme sonrası tek seferlik importer'ı yeniden
  çalıştırın, worker'ı restart edin ve import doğrulamasını tekrarlayın.
