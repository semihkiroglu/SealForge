# SealForge dokümantasyonu

SealForge, açık sertifika kullanma yetkileriyle çalışan, denetlenebilir PKCS#11 kod imzalama altyapısıdır.

## İçerik

- [Mimari](architecture.md) — Bileşenler ve veri akışı
- [Signing Permissions tasarımı](signing-permissions-design.md) — Token envanteri, sertifika yetkileri ve fail-closed imzalama
- [Uyumsuz kurulumları yükseltme](signing-permissions-upgrade.md) — Backup, migration ön koşulları ve açık sıfırlama prosedürü
- [Güvenlik modeli](security-model.md) — Yetki sınırları, sahiplik, MFA, PIN ve hardening
- [Docker Compose deployment](deployment-docker-compose.md) — Altyapı ve bootstrap kurulumu; runtime ayarları UI + PostgreSQL'dedir
- [API referansı](api.md) — Explicit assignmentId, iş durumları ve sahibi tarafından indirme
- [Operasyon](operations.md) — Health kontrolleri ve sorun giderme
- [PIN koruma ve yaşam döngüsü](pin-file-guide.md) — Tarayıcıda şifreleme, şifreli saklama ve kısa ömürlü RAM lease
- [CA güven deposu](trust-store-guide.md) — CA sertifikalarını sağlama ve içe aktarma
- [Sürüm imzalama ve başlangıç güveni](release-signing.md) — Bağımsız hash kaydı, imzalı paket ve sabitlenmiş imaj kimliği
- [Testler](testing.md) — Unit, PostgreSQL integration, security, regression ve SoftHSM kapsamı
- [Fiziksel token E2E](physical-token-smoke-test.md) — Gerçek API/Worker akışı; fiziksel donanım olmadan başarılı sayılmaz
- [Yerel geliştirme](development.md) — Build, debug ve SoftHSM fixture'ları

## Arşiv denetim kayıtları

Bu kayıtlar belirtilen eski kaynak durumuna aittir; güncel test sonucu veya açık hata listesi değildir.

- [Test paketi denetimi](test-audit-report.md)
- [`SOFTHSM2_CONF` denetimi](SOFTHSM2_CONF-audit-report.md)

## Hızlı bağlantılar

- [Ana README](../README.md)
- [Değişiklik günlüğü](../CHANGELOG.md)
- [Ana Compose dosyası](../docker-compose.yml)
- [Nginx yapılandırması](../deploy/nginx/default.conf)
