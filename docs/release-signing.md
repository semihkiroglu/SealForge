# Sürüm imzalama ve başlangıç güveni

SealForge release doğrulaması iki katmanlıdır:

1. Release manifesti, installer release tarball'ını indirmeden önce `install.sh`
   içine gömülü minisign açık anahtarıyla doğrulanır.
2. Bağımsız bootstrap script'leri çalıştırılmadan önce operatör tarafından,
   GitHub dışı bir güven kaydına karşı doğrulanır.

Gömülü anahtar, bootstrap başladıktan sonraki paketi korur. Bootstrap
script'inin kendisinin değiştirilmiş gömülü anahtarla birlikte değiştirilmediğini
kanıtlayamaz; bant dışı kayıt bu bootstrap köken boşluğunu kapatır.

## Zorunlu bant dışı güven kaydı

Her release için release operatörü aşağıdaki değerleri GitHub deposundan ve
GitHub Release asset'lerinden ayrı bir kanaldan yayımlar (örn. kuruluşun
korumalı release register'ı veya parola yöneticisi kaydı):

- `install.sh` SHA-256 değeri.
- `uninstall.sh` SHA-256 değeri.
- Minisign açık anahtar parmak izi ve tam açık anahtar.
- Release tag'i ve birebir işaret ettiği commit SHA'sı (imzalı derlemede tag tam
  olarak HEAD'e işaret etmek zorundadır).

GitHub Release sayfası bu değerlerin tek kopyası olmamalıdır. Kayıt, release
asset'leri duyurulmadan önce yayımlanır ve operatör rollback ile olay incelemesi
için bir önceki kaydın kopyasını saklar.

## Bootstrap doğrulaması

Installer'ı önce indirin; yerel baytlarını korumalı release register'daki
değerlerle karşılaştırın ve ancak karşılaştırma geçtikten sonra çalıştırın.
Doğrudan boruya verilen çalıştırma (`curl ... | bash`) bu kontrolü atlar.
Kimliği doğrulanmış release akışından indirilen script'ler için karşılaştırma:

```bash
EXPECTED_INSTALL_SHA256='<korumalı release register değeri>'
EXPECTED_UNINSTALL_SHA256='<korumalı release register değeri>'

test "$(sha256sum install.sh | awk '{print $1}')" = "$EXPECTED_INSTALL_SHA256"
test "$(sha256sum uninstall.sh | awk '{print $1}')" = "$EXPECTED_UNINSTALL_SHA256"
chmod 0755 install.sh uninstall.sh
```

Değerleri aynı güvensiz indirme oturumundan kopyalanan hash'lerle değiştirmeyin.
Karşılaştırmalardan biri başarısız olursa script'i çalıştırmayın; dosyaları
saklayın ve uyuşmazlığı release operatörüne bildirin.

Installer ardından `install-manifest.sha256` dosyasını gömülü minisign anahtarıyla
bağımsız doğrular ve canonical release içerik digest'ini kontrol eder. Canonical
manifest v2'de arşiv özeti, arşivdeki dosya (`f`) ve dizin (`d`) kayıtlarının
sıralanmış `path\0type\0mode\0sha256\n` dizisinden hesaplanır. Manifestin `a`
satırı bu özeti tutar; minisign imzası manifestin tamamını korur. Böylece yol,
girdi türü, normalize edilmiş mod ve içerik SHA-256 birlikte bağlanır. Bu yüzden gzip ve tar konteyner baytları builder'lar arasında
farklılaşabilir (`build-release.sh` gzip `mtime=0` ile deterministik üretir) ama
dosya bütünlüğü kontrolü zayıflamaz.

## Anahtar rotasyonu ve iptal

1. Yerine geçecek minisign anahtarını çevrimdışı, operatörün kontrolündeki bir
   ortamda üretin.
2. Yeni açık anahtar parmak izini ve tam açık anahtarı bant dışı release
   register'a kaydedin. Eski parmak izini "retiring" olarak işaretleyin; sessizce
   değiştirmeyin.
3. `install.sh` içindeki gömülü açık anahtarı güncelleyin; release'i HEAD'e
   birebir işaret eden, sabitlenmiş operatör parmak iziyle GPG-imzalı annotated
   tag'den derleyin ve imzalı manifesti yeni anahtarla doğrulayın.
4. Yeni bootstrap checksum'larını ve tag/commit bağını release asset'leri
   duyurulmadan önce ayrı kanaldan yayımlayın.
5. Geçiş penceresinde yalnız rollback için gereken, açıkça listelenmiş eski
   release kayıtlarını kabul edin. Listelenmeyen anahtarı veya parmak izi iptal
   edilmiş anahtarı kabul etmeyin.
6. Geçişten sonra eski anahtarı bant dışı register'da revoked işaretleyin, ilgili
   release otomasyon sırrını döndürün, olay nedenini ve geçerlilik zamanını
   kaydedin. İptal edilmiş anahtarı asla yeniden kullanmayın.

Bootstrap veya imzalama anahtarının ele geçirildiği şüphesinde davranış
fail-closed'dur: release yayınını durdurun, etkilenen parmak izini harici
register'da iptal edin, olay kaydı yayımlayın ve yeni üretilmiş anahtarla yeni
release çıkarın.

## Çevrimdışı Docker imaj yayını ve release register

Docker Hub imaj yayını, imzalı release yayınıyla aynı ayrı kontrol sınırını izler.
İmaj yayın iş akışı yalnızca bildirim verir; registry'ye giriş yapmaz veya
imaj yayımlamaz. Test iş akışı ise doğrulama için yerel imaj derler; bu imajları
registry'ye göndermez. Operatör, yerel doğrulama paketi geçtikten sonra kontrollü bir makinede
çalışır ve registry kimlik bilgisini depodan ve GitHub Actions'tan ayrı tutar.

Güncel imaj sözleşmesi **yalnız linux/arm64** destekler. Bir amd64 manifesti
build edilip push edilene ve bağımsız doğrulanana kadar `linux/amd64` desteğini
yayımlamayın veya belgelemeyin.

Sürüm etiketi ve imaj digest'leri bu dokümandan değil korumalı release
register'dan okunur; `docker-compose.prod.yml` her imaj için
`SEALFORGE_IMAGE_VERSION` ile `sha256:` digest'ini birlikte zorunlu tutar ve
tag-only referansı kabul etmez. Repodaki `v1.0.0-beta.5` gibi değerler (örn.
`deploy/scripts/verify-production-images.sh` içindeki varsayılan) kaynak içi
varsayılanlardır; korumalı register'daki güncel kaydın yerine geçmez. Yayımlanacak
sürümü ve digest'leri korumalı release register'dan okuyun; bu dokümandaki
`<current-release-tag>` yer tutucusu register'daki güncel release etiketidir.

`SEALFORGE_IMAGE_VERSION` hem resmi SemVer hem Docker tag gramerini sağlamalıdır,
çünkü bu bölümdeki her imaj referansına interpolate edilir. SemVer prerelease
tanımlayıcısı tek tire olabilir (örn. `v1.2.3--`), ancak `+build` metadata'sı
reddedilir çünkü Docker tag grameri `+` kabul etmez. Kural iki script'te ortaktır:
`tests/ci/version-grammar.sh`.

```bash
# Etkileşimli olarak veya operatörün credential helper'ıyla kimlik doğrulayın.
docker login docker.io

VERSION='<current-release-tag>'
REPOSITORY=docker.io/semihkiroglu/sealforge

# Üç bileşeni temiz, doğrulanmış release ağacından build edip yayımlayın.
docker buildx build --platform linux/arm64 \
  --file deploy/docker/web/Dockerfile \
  --tag "${REPOSITORY}:web-${VERSION}" --push .
docker buildx build --platform linux/arm64 \
  --file deploy/docker/worker/Dockerfile \
  --tag "${REPOSITORY}:worker-jsign-${VERSION}" --push .
docker buildx build --platform linux/arm64 \
  --file deploy/nginx/Dockerfile \
  --tag "${REPOSITORY}:nginx-${VERSION}" --push .

# Kimliği doğrulanmışken her yayımlanmış imajı inceleyin. Tam index digest'ini
# ve listelenen linux/arm64 platformunu korumalı release register'a kaydedin.
for component in web worker-jsign nginx; do
  docker buildx imagetools inspect "${REPOSITORY}:${component}-${VERSION}"
done
```

Korumalı release register; release tag'ini ve commit'ini bu üç imaj index
digest'ine, gözlenen platform kümesine ve private registry kimlik doğrulama
gereksinimine bağlar. Deployment bu register değerlerini
`SEALFORGE_WEB_IMAGE_DIGEST`, `SEALFORGE_WORKER_IMAGE_DIGEST` ve
`SEALFORGE_NGINX_IMAGE_DIGEST` olarak dışa aktarır;
`deploy/scripts/verify-production-images.sh` Compose çalışmadan önce arm64 host
üzerinde tam digest'i ve linux/arm64 manifestini doğrular (attestation
`unknown/unknown` girdileri platform sayılmaz). Depo bilinçli olarak canlı
registry kimlik bilgisi veya uydurulmuş digest değeri içermez.

## Yerel/çevrimdışı release yayını

Release imzalama ve yayını bilinçli olarak GitHub Actions dışındadır. Hiçbir depo
workflow'u imzalama anahtarı sırrı almaz, tag kontrollü bir release workflow'unu
checkout etmez veya imzalı asset yayımlamaz; `release.yml` ve
`docker-hub-publish.yml` yalnız `workflow_dispatch` + `contents: read` ile
çalışan, sır içermeyen bildirim workflow'larıdır. Operatör minisign özel
anahtarını ve tag imzalama anahtarını çevrimdışı veya ayrı kontrol edilen bir
ortamda tutar.

Derlemeden önce tag imzalayıcısının açık anahtarını korumalı release register'dan
geçici bir GPG home'a import edin ve sabitlenmiş parmak izini kaydedin:

```bash
export GNUPGHOME="$(mktemp -d)"
chmod 0700 "$GNUPGHOME"
gpg --import /path/to/protected/tag-signer-public-key.asc
TAG_SIGNER_FINGERPRINT='<korumalı release register tam parmak izi>'
git fetch --tags origin
```

Release tag'i tam olarak HEAD'e (checkout edilen commit) işaret etmelidir; bir
ataya işaret eden bayat tag'ler reddedilir. `tests/ci/build-release.sh` tag
eksikse, lightweight ise, imzasızsa veya sabitlenmiş parmak izinden başka bir
parmak iziyle imzalıysa hard-fail eder. İmzalı derleme temiz worktree ister;
`assume-unchanged`/`skip-worktree` bayraklı index girdileri de reddedilir.
Derleme ve imzalama yerelde yapılır; `--signing-key` yalnızca özel anahtar
dosyasının **yolunu** alır:

```bash
bash tests/ci/build-release.sh \
  --version "$VERSION" \
  --signing-key /path/to/offline/sealforge-minisign.key \
  --tag-signer-fingerprint "$TAG_SIGNER_FINGERPRINT" \
  --output-dir ./dist/release
```

Özel anahtarın kendisi (malzeme) hiçbir zaman depoya, CI değişkenlerine, kabuk
geçmişine veya release asset'lerine kopyalanmaz; komut satırında da yalnızca
dosya yolu görünür. İmzalı modda komut ayrıca üretilen minisign açık anahtarını
`install.sh` içinde pinlenmiş açık anahtarla karşılaştırır ve eşleşmezse
başarısız olur.

`--version <current-release-tag>` şablonundaki etiketi korumalı sürüm kaydından
alıp `VERSION` değişkenine yazın; yer tutucuyu aynen çalıştırmayın. Kaynak kayması
kontrolü imzalı release akışından ayrı bir moddur:

```bash
bash tests/ci/build-release.sh --version "$VERSION" --check --output-dir ./dist/check
```

Bu komut tarball ve manifesti üretir, repo kökünde izlenen `install-manifest.sha256` ile
bayt bayt karşılaştırır ve fark varsa başarısız olur. `--check` tag
doğrulamasını, minisign imzalamayı ve gömülü anahtar pin karşılaştırmasını
atlar; bu nedenle imzalı release kanıtı değil, yalnızca kaynak/manifest kayması
kontrolüdür. `--allow-dirty` yalnız yerel inceleme içindir; imzalı derlemede
yasaktır. `--version` her modda açıkça verilmelidir; sürüm asla tahmin edilmez.

Çıktı asset listesini ve checksum'ları gözden geçirin; ardından beş asset'i
kontrollü release makinesinden yayımlayın:

- `install.sh`
- `uninstall.sh`
- `install-manifest.sha256`
- `install-manifest.sha256.minisig`
- `sealforge-<current-release-tag>.tar.gz`

GitHub Release arayüzünü veya `gh release create` komutunu yalnızca bu kontrollü
makineden, yerel derleme ve tam test paketi geçtikten sonra kullanın. Yayımlanan
asset'leri aynı açık anahtarla doğrulayın ve rollback için release register
kaydını saklayın. Özel anahtar malzemesini asla depoya, CI değişkenlerine, komut
satırı argümanlarına (dosya yolu dışında), kabuk geçmişine veya release
asset'lerine kopyalamayın.

Installer yalnızca canonical manifest v2 formatını kabul eder
(`digest  mode  type  path` satırları; iki boşluk ayraçlı). Digest, yol + girdi
türü + normalize edilmiş mod + içerik SHA-256 bağını taşır; çıkarma sonrası açık
mod normalizasyonu ve imzalı yol/mod allowlist kontrolü yapılır. Bu, değiştirilmiş
mod metadata'sı taşıyan bir tarball'ın Compose veya script semantiğini
değiştirmesini engeller.
