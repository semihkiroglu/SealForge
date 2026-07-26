# SoftHSM ile Development/Test Signing

SealForge signing pipeline'ini hardware token olmadan test edebilmek icin SoftHSM2 entegrasyonu.

## Amac
Production'da SafeNet eToken (libeToken.so), test/CI'da SoftHSM2 (libsofthsm2.so).
SoftHSM sadece test amaclidir, production'da ASLA kullanilmaz.

## Dosya Yapisi
- .softhsm/ — SoftHSM token konfigurasyonu
- scripts/setup-softhsm.sh — Token kurulum scripti
- docker-compose.ci.yml — CI icin SoftHSM'li worker
- tests/SealForge.Tests/SoftHsmSigningTool.cs — ISigningTool implementasyonu
- tests/SealForge.Tests/SoftHsmSigningToolTests.cs — Birim testler

## Kurulum
sudo apt install softhsm2 opensc openssl
./scripts/setup-softhsm.sh
source .softhsm/.env.softhsm

## Test
Birim testler: dotnet test --filter "FullyQualifiedName~SoftHsmSigningToolTests"
Docker Compose CI: docker compose -f docker-compose.ci.yml up -d

## Production Kodu Etkilenmez
Worker Program.cs: builder.Services.AddSingleton<ISigningTool, JsignSigningTool>();
SoftHsmSigningTool sadece test projesinde tanimlidir.
