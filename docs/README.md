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
- [Şifreli PIN yaşam döngüsü](pin-file-guide.md) — Browser encryption, encrypted store ve kısa ömürlü RAM lease
- [Trust store](trust-store-guide.md) — CA sertifikalarını sağlama ve import
- [Testler](testing.md) — Unit, PostgreSQL integration, security, regression ve SoftHSM kapsamı
- [Fiziksel token E2E](physical-token-smoke-test.md) — Gerçek API/Worker akışı; fiziksel donanım olmadan başarılı sayılmaz
- [Yerel geliştirme](development.md) — Build, debug ve SoftHSM fixture'ları

## Hızlı bağlantılar

- [Ana README](../README.md)
- [Changelog](../CHANGELOG.md)
- [Canonical Compose](../docker-compose.yml)
- [Nginx yapılandırması](../deploy/nginx/default.conf)
